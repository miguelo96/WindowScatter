using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace WindowScatter
{
    /// <summary>Notification-area icon: the app's only persistent UI.</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly Forms.NotifyIcon icon;
        private readonly Icon image;
        private readonly Forms.ToolStripMenuItem scatterItem;
        private readonly Forms.ToolStripMenuItem updateItem;
        private readonly Forms.ToolStripSeparator updateSeparator;
        private string? updateUrl;
        private string? balloonUrl; // what clicking the current notification opens
        private readonly Forms.ToolStripMenuItem titlesItem;
        private readonly Forms.ToolStripMenuItem colorMenu;
        private readonly Forms.ToolStripMenuItem dimItem;
        private readonly Forms.ToolStripMenuItem blurItem;
        private readonly Forms.ToolStripMenuItem startupItem;
        private readonly Forms.ToolStripMenuItem cornerMenu;
        private readonly Action<Action<AppSettings>> updateSettings;

        public TrayIcon(Action onScatter, Action onSettings, Action<Action<AppSettings>> updateSettings, Action onExit)
        {
            this.updateSettings = updateSettings;
            image = CreateIcon();

            var menu = new Forms.ContextMenuStrip();

            // Hidden until a newer release is found.
            updateItem = new Forms.ToolStripMenuItem("Update available", null, (_, _) => { if (updateUrl != null) OpenUrl(updateUrl); }) { Visible = false };
            updateSeparator = new Forms.ToolStripSeparator { Visible = false };
            menu.Items.Add(updateItem);
            menu.Items.Add(updateSeparator);

            scatterItem = new Forms.ToolStripMenuItem("Scatter windows", null, (_, _) => onScatter());
            scatterItem.Font = new Font(scatterItem.Font, System.Drawing.FontStyle.Bold);
            menu.Items.Add(scatterItem);
            menu.Items.Add(new Forms.ToolStripSeparator());

            cornerMenu = new Forms.ToolStripMenuItem("Hot corner");
            cornerMenu.DropDownItems.Add(CornerItem("Off", null));
            cornerMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
            cornerMenu.DropDownItems.Add(CornerItem("Top left", "TopLeft"));
            cornerMenu.DropDownItems.Add(CornerItem("Top right", "TopRight"));
            cornerMenu.DropDownItems.Add(CornerItem("Bottom left", "BottomLeft"));
            cornerMenu.DropDownItems.Add(CornerItem("Bottom right", "BottomRight"));
            menu.Items.Add(cornerMenu);

            var backgroundMenu = new Forms.ToolStripMenuItem("Background");
            dimItem = new Forms.ToolStripMenuItem("Dim", null, (_, _) => updateSettings(s => s.BackgroundStyle = "Dim"));
            blurItem = new Forms.ToolStripMenuItem("Blur", null, (_, _) => updateSettings(s => s.BackgroundStyle = "Blur"));
            backgroundMenu.DropDownItems.Add(dimItem);
            backgroundMenu.DropDownItems.Add(blurItem);
            menu.Items.Add(backgroundMenu);

            colorMenu = new Forms.ToolStripMenuItem("Highlight color");
            colorMenu.DropDownItems.Add(ColorItem("White", "White"));
            colorMenu.DropDownItems.Add(ColorItem("Blue", "#0A84FF"));
            colorMenu.DropDownItems.Add(ColorItem("Windows accent color", "Accent"));
            menu.Items.Add(colorMenu);

            titlesItem = new Forms.ToolStripMenuItem("Show window titles");
            titlesItem.Click += (_, _) => updateSettings(s => s.ShowWindowTitles = !s.ShowWindowTitles);
            menu.Items.Add(titlesItem);

            startupItem = new Forms.ToolStripMenuItem("Run on startup");
            startupItem.Click += (_, _) => updateSettings(s => s.RunOnStartup = !s.RunOnStartup);
            menu.Items.Add(startupItem);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(new Forms.ToolStripMenuItem("Settings...", null, (_, _) => onSettings()));
            menu.Items.Add(new Forms.ToolStripMenuItem("Open settings file", null, (_, _) => OpenFile(AppSettings.SettingsPath)));
            menu.Items.Add(new Forms.ToolStripMenuItem("Open log", null, (_, _) => OpenFile(Log.FilePath)));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => onExit()));

            icon = new Forms.NotifyIcon
            {
                Icon = image,
                ContextMenuStrip = menu,
                Visible = true,
            };
            icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) onScatter(); };
            icon.BalloonTipClicked += (_, _) => { if (balloonUrl != null) OpenUrl(balloonUrl); };
        }

        private Forms.ToolStripMenuItem ColorItem(string text, string value)
        {
            var item = new Forms.ToolStripMenuItem(text) { Tag = value };
            item.Click += (_, _) => updateSettings(s => s.HighlightColor = value);
            return item;
        }

        private Forms.ToolStripMenuItem CornerItem(string text, string? corner)
        {
            var item = new Forms.ToolStripMenuItem(text) { Tag = corner };
            item.Click += (_, _) => updateSettings(s =>
            {
                s.EnableHotCorners = corner != null;
                if (corner != null) s.HotCornerPosition = corner;
            });
            return item;
        }

        /// <summary>Reflects the current settings in the menu and tooltip.</summary>
        public void Update(AppSettings settings, string hotkeyText)
        {
            icon.Text = $"WindowScatter ({hotkeyText})";
            scatterItem.ShortcutKeyDisplayString = hotkeyText;
            scatterItem.ShowShortcutKeys = true;
            titlesItem.Checked = settings.ShowWindowTitles;
            foreach (var item in colorMenu.DropDownItems)
                if (item is Forms.ToolStripMenuItem mi)
                    mi.Checked = string.Equals(mi.Tag as string, settings.HighlightColor?.Trim(), StringComparison.OrdinalIgnoreCase);
            dimItem.Checked = !settings.BlurBackground;
            blurItem.Checked = settings.BlurBackground;
            startupItem.Checked = settings.RunOnStartup;
            foreach (var item in cornerMenu.DropDownItems)
            {
                if (item is Forms.ToolStripMenuItem mi)
                {
                    string? corner = mi.Tag as string;
                    mi.Checked = settings.EnableHotCorners ? corner == settings.HotCornerPosition : corner == null;
                }
            }
        }

        /// <summary>Adds "Download vX" to the top of the menu and says so once.</summary>
        public void ShowUpdate(string version, string url)
        {
            updateUrl = url;
            updateItem.Text = $"Download WindowScatter {version}";
            updateItem.Visible = updateSeparator.Visible = true;
            ShowBalloon($"WindowScatter {version} is available", "Click here or use the tray menu to open the download page.", url);
        }

        public void ShowBalloon(string title, string text, string? url = null)
        {
            balloonUrl = url;
            try { icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info); }
            catch (Exception ex) { Log.Error("Showing notification", ex); }
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error($"Opening {url}", ex); }
        }

        private static void OpenFile(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path))
                    System.IO.File.AppendAllText(path, "");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error($"Opening {path}", ex);
            }
        }

        /// <summary>Draws a small "scattered windows" glyph so the icon is recognisable.</summary>
        private static Icon CreateIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                DrawWindow(g, new RectangleF(1, 3, 17, 13), Color.FromArgb(255, 77, 163, 255));
                DrawWindow(g, new RectangleF(14, 1, 17, 12), Color.FromArgb(255, 255, 159, 67));
                DrawWindow(g, new RectangleF(7, 16, 19, 14), Color.FromArgb(255, 72, 207, 133));
            }
            IntPtr h = bmp.GetHicon();
            try
            {
                return (Icon)Icon.FromHandle(h).Clone();
            }
            finally
            {
                DestroyIcon(h);
            }
        }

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

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
            image.Dispose();
        }
    }
}
