using System.Windows.Media;

namespace WindowScatter.Tests;

public class AppSettingsTests
{
    [Theory]
    [InlineData("{\"HotCornerDelay\": 000}", "{\"HotCornerDelay\": 0}")]
    [InlineData("{\"HotCornerDelay\": 0500}", "{\"HotCornerDelay\": 500}")]
    [InlineData("{\"A\": -007}", "{\"A\": -7}")]
    [InlineData("{\"A\": [01, 002]}", "{\"A\": [1, 2]}")]
    [InlineData("{\"A\": 0.25, \"B\": 0, \"C\": 100}", "{\"A\": 0.25, \"B\": 0, \"C\": 100}")]
    [InlineData("{\"Hotkey\": \"007\"}", "{\"Hotkey\": \"007\"}")] // strings untouched
    public void Strips_leading_zeros_from_numbers_only(string json, string expected)
    {
        Assert.Equal(expected, AppSettings.StripLeadingZeros(json));
    }

    [Fact]
    public void Parses_zero_padded_delay() // issue #18
    {
        var s = AppSettings.Parse("{ \"HotCornerDelay\": 000, }")!;
        Assert.Equal(0, s.HotCornerDelay);
    }

    [Fact]
    public void Glow_is_on_unless_turned_off()
    {
        Assert.True(AppSettings.Parse("{}")!.HighlightGlow);
        Assert.False(AppSettings.Parse("{ \"HighlightGlow\": false }")!.HighlightGlow);
    }

    [Fact]
    public void Rounded_corners_are_on_unless_turned_off()
    {
        Assert.True(AppSettings.Parse("{}")!.RoundedCorners);
        Assert.False(AppSettings.Parse("{ \"RoundedCorners\": false }")!.RoundedCorners);
    }

    [Fact]
    public void Corner_radius_defaults_to_windows_and_stays_in_range()
    {
        Assert.Equal(8, AppSettings.Parse("{}")!.CornerRadius);
        Assert.Equal(16, AppSettings.Parse("{ \"CornerRadius\": 16 }")!.CornerRadius);
        Assert.Equal(24, AppSettings.Parse("{ \"CornerRadius\": 100 }")!.Normalize().CornerRadius);
        Assert.Equal(1, AppSettings.Parse("{ \"CornerRadius\": -3 }")!.Normalize().CornerRadius);
    }

    [Fact]
    public void Parses_comments_and_any_case()
    {
        var s = AppSettings.Parse("{ // comment\n \"backgroundstyle\": \"Blur\", \"animationspeed\": \"0.5\" }")!;
        Assert.Equal("Blur", s.BackgroundStyle);
        Assert.Equal(0.5, s.AnimationSpeed);
    }

    [Fact]
    public void Normalize_clamps_and_repairs_values()
    {
        var s = new AppSettings
        {
            Hotkey = "Win+Nope",
            HotCornerPosition = " bottomright ",
            HotCornerDelay = 99999,
            AnimationSpeed = 10,
            ReturnAnimationSpeed = -1,
            BackgroundDim = double.NaN,
            BackgroundStyle = "BLUR",
            HighlightColor = "not a color",
        }.Normalize();

        Assert.Equal("Win+W", s.Hotkey);
        Assert.Equal("BottomRight", s.HotCornerPosition);
        Assert.Equal(10000, s.HotCornerDelay);
        Assert.Equal(3.0, s.AnimationSpeed);
        Assert.Equal(0.0, s.ReturnAnimationSpeed);
        Assert.Equal(0.35, s.BackgroundDim);
        Assert.True(s.BlurBackground);
        Assert.Equal("White", s.HighlightColor);
    }

    [Theory]
    [InlineData("Win+Shift+W", "Win+Shift+W")]
    [InlineData(" Ctrl+Alt+A ", "Ctrl+Alt+A")]
    [InlineData("", "")]
    [InlineData("Win+Nope", "")]   // invalid: off, unlike the main hotkey
    [InlineData("Win+W", "")]      // same as the main hotkey: off
    public void App_hotkey_is_validated(string text, string expected)
    {
        Assert.Equal(expected, new AppSettings { AppWindowsHotkey = text }.Normalize().AppWindowsHotkey);
    }

    [Fact]
    public void Unknown_background_style_means_dim()
    {
        Assert.False(new AppSettings { BackgroundStyle = "Sparkles" }.Normalize().BlurBackground);
    }

    [Fact]
    public void Return_duration_defaults_to_animation_speed()
    {
        Assert.Equal(0.4, new AppSettings { AnimationSpeed = 0.4 }.ReturnDuration);
        Assert.Equal(1.2, new AppSettings { AnimationSpeed = 0.4, ReturnAnimationSpeed = 1.2 }.ReturnDuration);
    }

    [Theory]
    [InlineData("White", 255, 255, 255)]
    [InlineData("DodgerBlue", 0x1E, 0x90, 0xFF)]
    [InlineData("#0A84FF", 0x0A, 0x84, 0xFF)]
    [InlineData(" #ff0000 ", 255, 0, 0)]
    public void Resolves_highlight_colors(string text, byte r, byte g, byte b)
    {
        var c = new AppSettings { HighlightColor = text }.Normalize().ResolveHighlightColor();
        Assert.Equal(Color.FromRgb(r, g, b), Color.FromRgb(c.R, c.G, c.B));
    }

    [Fact]
    public void Accent_color_resolves_to_something_opaque()
    {
        var s = new AppSettings { HighlightColor = "Accent" }.Normalize();
        Assert.Equal("Accent", s.HighlightColor);
        Assert.Equal(255, s.ResolveHighlightColor().A);
    }
}

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("v3.2", "3.1.1", true)]
    [InlineData("v3.1.2", "3.1.1", true)]
    [InlineData("4.0", "3.9.9", true)]
    [InlineData("v3.1.1", "3.1.1", false)]
    [InlineData("v3.1", "3.1.1", false)]
    [InlineData("v3.0", "3.1.1", false)]
    [InlineData("v3.2-beta", "3.1.1", true)]
    [InlineData("v4", "3.1.1", true)]
    [InlineData("latest", "3.1.1", false)]
    [InlineData("", "3.1.1", false)]
    public void Compares_release_tags_with_the_running_version(string tag, string current, bool newer)
    {
        Assert.Equal(newer, UpdateChecker.IsNewer(tag, Version.Parse(current)));
    }
}

public class BlurMixTests
{
    [Theory]
    [InlineData(1.0, 0.35)]
    [InlineData(0.5, 0.35)]
    [InlineData(0.0, 0.35)]
    [InlineData(0.3, 0.0)]
    [InlineData(0.7, 1.0)]
    [InlineData(0.0, 0.0)]
    public void Mixes_blur_and_sharp_desktop_at_the_same_dim(double strength, double dim)
    {
        var (dimOpacity, sharpOpacity) = MainWindow.BlurMix(strength, dim);
        // Sharp layer (a DWM thumbnail) on top, then the dim layer over the blur.
        double sharp = sharpOpacity / 255.0;
        double blurred = (1 - sharp) * (1 - dimOpacity);
        Assert.Equal((1 - strength) * (1 - dim), sharp, 0.005); // opacity is a byte
        Assert.Equal(strength * (1 - dim), blurred, 0.005);
    }
}
