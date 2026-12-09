namespace WindowScatter.Tests;

public class LayoutTests
{
    private static readonly ThumbRect Area = new(0, 0, 1920, 1032); // 1080p minus a taskbar
    private const double Label = 30;

    private static WindowInfo Win(int x, int y, int w, int h) => new()
    {
        Title = $"{x},{y}",
        FrameRect = new Win32Interop.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h },
    };

    /// <summary>Random but repeatable windows: mixed sizes, some maximized.</summary>
    private static List<WindowInfo> Windows(int n, int seed)
    {
        var rng = new Random(seed);
        var list = new List<WindowInfo>();
        for (int i = 0; i < n; i++)
        {
            if (rng.Next(4) == 0) { list.Add(Win(-8, -8, 1936, 1048)); continue; }
            int w = rng.Next(400, 1400), h = rng.Next(300, 900);
            list.Add(Win(rng.Next(0, 1920 - w), rng.Next(0, 1032 - h), w, h));
        }
        return list;
    }

    public static TheoryData<int, int> Cases()
    {
        var data = new TheoryData<int, int>();
        foreach (int n in new[] { 1, 2, 3, 4, 5, 6, 8, 11, 16, 24, 30 })
            for (int seed = 1; seed <= 3; seed++)
                data.Add(n, seed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_window_gets_one_thumbnail_on_screen(int n, int seed)
    {
        var windows = Windows(n, seed);
        var layout = WindowLayoutCalculator.Calculate(windows, Area, 1.0, reserveLabelSpace: true);

        Assert.Equal(n, layout.Count);
        Assert.Equal(windows, layout.Select(l => l.Window)); // input (Z) order
        foreach (var l in layout)
        {
            Assert.True(l.Width > 0 && l.Height > 0);
            Assert.InRange(l.X, Area.X, Area.X + Area.W - l.Width + 0.5);
            Assert.InRange(l.Y, Area.Y, Area.Y + Area.H - l.Height - Label + 0.5);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thumbnails_keep_shape_and_never_grow_past_80_percent(int n, int seed)
    {
        foreach (var l in WindowLayoutCalculator.Calculate(Windows(n, seed), Area, 1.0, true))
        {
            double real = (double)l.Window.Width / l.Window.Height;
            Assert.InRange(l.Width / l.Height, real * 0.99, real * 1.01);
            Assert.True(l.Width <= l.Window.Width * 0.8 + 0.5, $"{l.Width} vs window {l.Window.Width}");
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thumbnails_and_titles_do_not_overlap(int n, int seed)
    {
        var r = WindowLayoutCalculator.Calculate(Windows(n, seed), Area, 1.0, true)
            .Select(l => new ThumbRect(l.X, l.Y, l.Width, l.Height + Label)).ToList();
        for (int i = 0; i < r.Count; i++)
            for (int j = i + 1; j < r.Count; j++)
                Assert.False(Overlaps(r[i], r[j]), $"{i} and {j} overlap");
    }

    [Fact]
    public void Few_windows_get_big_thumbnails()
    {
        // Three maximized windows used to stack in one column and stay tiny.
        var windows = new List<WindowInfo>
        {
            Win(-8, -8, 1936, 1048), Win(-8, -8, 1936, 1048), Win(-8, -8, 1936, 1048),
            Win(560, 200, 800, 600), Win(100, 100, 900, 650), Win(900, 400, 900, 650),
        };
        for (int run = 0; run < 5; run++)
        {
            var layout = WindowLayoutCalculator.Calculate(windows, Area, 1.0, true);
            double covered = layout.Sum(l => l.Width * l.Height) / (Area.W * Area.H);
            Assert.True(covered > 0.3, $"thumbnails cover only {covered:P0} of the screen");
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(10)]
    public void Active_window_goes_to_the_middle(int n)
    {
        for (int seed = 1; seed <= 10; seed++)
        {
            var windows = Windows(n, seed);
            var active = windows[seed % n];
            var l = WindowLayoutCalculator.Calculate(windows, Area, 1.0, true, centerOn: active).Single(x => x.Window == active);
            double dx = l.X + l.Width / 2 - Area.W / 2, dy = l.Y + l.Height / 2 - Area.H / 2;
            // Its thumbnail covers the screen center, or nearly.
            Assert.True(Math.Abs(dx) < l.Width / 2 + 60 && Math.Abs(dy) < l.Height / 2 + 60,
                $"seed {seed}: center off by ({dx:F0}, {dy:F0}), thumbnail {l.Width:F0}x{l.Height:F0}");
        }
    }

    [Fact]
    public void Layout_is_shifted_into_the_work_area()
    {
        var area = new ThumbRect(0, 48, 1920, 1032); // taskbar on top
        foreach (var l in WindowLayoutCalculator.Calculate(Windows(6, 7), area, 1.0, true))
            Assert.True(l.Y >= 48);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(15)]
    public void Insert_makes_room_without_overlaps(int n)
    {
        var layout = WindowLayoutCalculator.Calculate(Windows(n, 42), Area, 1.0, true);
        var existing = layout.Select(l => new ThumbRect(l.X, l.Y, l.Width, l.Height)).ToList();
        double scale = layout[0].Width / layout[0].Window.Width;

        var placed = WindowLayoutCalculator.Insert(existing, Win(700, 300, 800, 500), scale, Area, 1.0, true);
        if (placed == null) return; // no room: the app reflows everything instead

        Assert.Equal(n + 1, placed.Length);
        var r = placed.Select(p => new ThumbRect(p.X, p.Y, p.W, p.H + Label)).ToList();
        for (int i = 0; i < r.Count; i++)
        {
            Assert.InRange(r[i].X, -0.5, Area.W - r[i].W + 0.5);
            Assert.InRange(r[i].Y, -0.5, Area.H - r[i].H + 0.5);
            for (int j = i + 1; j < r.Count; j++)
                Assert.False(Overlaps(r[i], r[j]), $"{i} and {j} overlap");
        }
    }

    [Fact]
    public void Scaled_keeps_the_center()
    {
        var r = new ThumbRect(100, 200, 400, 300);
        var s = r.Scaled(0.5);
        Assert.Equal(r.CenterX, s.CenterX, 6);
        Assert.Equal(r.CenterY, s.CenterY, 6);
        Assert.Equal(200, s.W, 6);
        Assert.Equal(150, s.H, 6);
    }

    private static bool Overlaps(ThumbRect a, ThumbRect b) =>
        a.X < b.X + b.W - 0.5 && b.X < a.X + a.W - 0.5 &&
        a.Y < b.Y + b.H - 0.5 && b.Y < a.Y + a.H - 0.5;

    [Theory]
    [InlineData(30, 1)]
    [InlineData(30, 2)]
    [InlineData(12, 3)]
    public void Closing_all_but_two_lets_them_grow(int n, int seed)
    {
        var windows = Windows(n, seed);
        var layouts = WindowLayoutCalculator.Calculate(windows, Area, 1.0, true);
        var kept = new[] { layouts[0], layouts[n / 2] }
            .Select(l => (l.Window, new ThumbRect(l.X, l.Y, l.Width, l.Height))).ToList();

        var grown = WindowLayoutCalculator.Regrow(kept, Area, 1.0, true);

        Assert.NotNull(grown);
        for (int i = 0; i < 2; i++)
        {
            var before = kept[i].Item2;
            var after = grown![i];
            Assert.True(after.W * after.H > 3 * before.W * before.H, $"thumbnail {i} only went from {before.W:0}x{before.H:0} to {after.W:0}x{after.H:0}");
            Assert.Equal(before.W / before.H, after.W / after.H, 2); // same shape
            Assert.True(after.X >= Area.X && after.Y >= Area.Y && after.X + after.W <= Area.X + Area.W && after.Y + after.H + Label <= Area.Y + Area.H);
        }
        var (a, b) = (grown![0], grown[1]);
        bool apart = a.X + a.W <= b.X || b.X + b.W <= a.X || a.Y + a.H + Label <= b.Y || b.Y + b.H + Label <= a.Y;
        Assert.True(apart, "the two thumbnails overlap");
        // Same arrangement: whichever was further left still is (unless they were stacked).
        if (Math.Abs(kept[0].Item2.CenterX - kept[1].Item2.CenterX) > 100)
            Assert.Equal(kept[0].Item2.CenterX < kept[1].Item2.CenterX, a.CenterX < b.CenterX);
    }

    [Fact]
    public void A_closed_window_leaves_no_hole_its_neighbours_can_fill()
    {
        // Three on top; Claude in the middle row and a window bottom-left. The
        // bottom-right window was closed: every row was still full, so growing
        // everyone by the same amount gained nothing. Claude should spread into the hole.
        var area = new ThumbRect(0, 0, 1920, 1080);
        WindowInfo Ff() => Win(0, 0, 1920, 1080);
        var claude = Win(200, 100, 1500, 957);
        var kept = new List<(WindowInfo, ThumbRect)>
        {
            (Ff(), new(50, 56, 552, 311)), (Ff(), new(631, 50, 552, 311)), (Ff(), new(1318, 50, 552, 311)),
            (claude, new(760, 420, 423, 270)), (Ff(), new(60, 685, 552, 310)),
        };

        var r = WindowLayoutCalculator.Regrow(kept, area, 1.0, true)!;

        Assert.True(r[3].W * r[3].H > 2 * 423 * 270, $"Claude only got {r[3].W:0}x{r[3].H:0}");
        Assert.True(r[3].CenterX > 1183, "Claude should move into the space on the right");
        Assert.True(r[4].W > 552, "the bottom-left window should grow too");
        var boxes = r.Select(x => new ThumbRect(x.X, x.Y, x.W, x.H + Label)).ToList();
        for (int i = 0; i < boxes.Count; i++)
        {
            Assert.InRange(boxes[i].X, -0.5, area.W - boxes[i].W + 0.5);
            Assert.InRange(boxes[i].Y, -0.5, area.H - boxes[i].H + 0.5);
            Assert.Equal((double)kept[i].Item1.Width / kept[i].Item1.Height, r[i].W / r[i].H, 2); // its window's shape
            for (int j = i + 1; j < boxes.Count; j++)
                Assert.False(Overlaps(boxes[i], boxes[j]), $"{i} and {j} overlap");
        }
        // Same arrangement: the top row stays above the rest.
        for (int i = 0; i < 3; i++)
            Assert.True(r[i].Y + r[i].H < r[3].Y && r[i].Y + r[i].H < r[4].Y);
    }
}
