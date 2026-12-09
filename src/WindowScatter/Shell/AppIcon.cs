using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace WindowScatter
{
    /// <summary>
    /// The app's icon: three overlapping windows. Drawn in code so the tray, the
    /// settings window/taskbar and the exe (Assets/WindowScatter.ico, written by
    /// scripts/make-icon.cs) all use exactly the same picture.
    /// </summary>
    public static class AppIcon
    {
        public static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

        private static byte[]? ico;

        /// <summary>A multi-size .ico (PNG frames) of the icon.</summary>
        public static byte[] Ico => ico ??= CreateIco(IcoSizes);

        /// <summary>The icon drawn at <paramref name="size"/> x <paramref name="size"/> px (designed on a 32 px grid).</summary>
        public static Bitmap Render(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 32f, size / 32f);
            DrawWindow(g, new RectangleF(1, 3, 17, 13), Color.FromArgb(255, 77, 163, 255));
            DrawWindow(g, new RectangleF(14, 1, 17, 12), Color.FromArgb(255, 255, 159, 67));
            DrawWindow(g, new RectangleF(7, 16, 19, 14), Color.FromArgb(255, 72, 207, 133));
            return bmp;
        }

        public static byte[] CreateIco(int[] sizes)
        {
            var images = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
            {
                using var bmp = Render(sizes[i]);
                using var png = new MemoryStream();
                bmp.Save(png, ImageFormat.Png);
                images[i] = png.ToArray();
            }

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((short)0); // reserved
            w.Write((short)1); // type: icon
            w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); // 0 means 256
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0);  // palette size
                w.Write((byte)0);  // reserved
                w.Write((short)1); // color planes
                w.Write((short)32); // bits per pixel
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>The icon at the size closest to <paramref name="size"/>.</summary>
        public static Icon ToIcon(Size size) => new Icon(new MemoryStream(Ico), size);

        /// <summary>For WPF windows: an .ico frame source, so each icon size picks its own frame.</summary>
        public static System.Windows.Media.ImageSource WindowIcon() =>
            System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(Ico));

        private static void DrawWindow(Graphics g, RectangleF r, Color color)
        {
            using var path = new GraphicsPath();
            float rad = 3;
            path.AddArc(r.X, r.Y, rad * 2, rad * 2, 180, 90);
            path.AddArc(r.Right - rad * 2, r.Y, rad * 2, rad * 2, 270, 90);
            path.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
            path.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(color);
            using var outline = new Pen(Color.FromArgb(200, 20, 20, 20), 1.2f);
            g.FillPath(fill, path);
            g.DrawPath(outline, path);
            using var bar = new SolidBrush(Color.FromArgb(120, 255, 255, 255));
            g.FillRectangle(bar, r.X + 2, r.Y + 2, r.Width - 4, 2.5f);
        }
    }
}
