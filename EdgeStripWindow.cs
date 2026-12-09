using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// The overlay stops one pixel short of the bottom of the monitor so Windows
    /// doesn't treat it as a fullscreen app (which would pause live wallpapers and
    /// drop the taskbar behind it). This one-pixel-high window fills that last row
    /// with the same desktop, dimmed like the overlay, so the real screen never
    /// shows through. It never takes focus or clicks.
    /// </summary>
    internal sealed class EdgeStripWindow : Window
    {
        private readonly DesktopCaptureManager desktop = new DesktopCaptureManager();
        private IntPtr hwnd;

        public EdgeStripWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Black;
            Title = "WindowScatter Edge";
            Left = -32000;
            Top = -32000;
            Width = 100;
            Height = 1;
        }

        public void Initialize()
        {
            hwnd = new WindowInteropHelper(this).EnsureHandle();
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
            int corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttributeInt(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }

        /// <summary>
        /// Puts the strip on the monitor's last row, directly under <paramref name="overlay"/>
        /// (so a taskbar raised above the overlay still covers it).
        /// </summary>
        public void ShowUnder(IntPtr overlay, MonitorHelper.MonitorBounds monitor, int rows, double dpiScale, byte opacity)
        {
            if (rows <= 0) return;
            Width = monitor.Width / dpiScale;
            Height = rows / dpiScale;
            if (!IsVisible) Show();
            SetWindowPos(hwnd, HWND_TOPMOST, -32000, -32000, monitor.Width, rows, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            if (!desktop.Capture(hwnd, monitor, rows))
            {
                HideStrip();
                return;
            }
            desktop.SetOpacity(opacity);
            SetWindowPos(hwnd, overlay, monitor.Left, monitor.Bottom - rows, monitor.Width, rows, SWP_NOACTIVATE);
        }

        /// <summary>Thread-safe: follows the overlay's dim animation.</summary>
        public void SetOpacity(byte opacity) => desktop.SetOpacity(opacity);

        public void KeepUnder(IntPtr overlay)
        {
            if (IsVisible)
                SetWindowPos(hwnd, overlay, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public void HideStrip()
        {
            desktop.Cleanup();
            if (IsVisible) Hide();
        }
    }
}
