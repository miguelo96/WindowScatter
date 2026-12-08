using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// For the blurred background: a plain window right under the overlay that
    /// shows the live desktop (a DWM thumbnail of it). The overlay then uses
    /// Windows' blur-behind, which blurs whatever is directly behind it, i.e. this
    /// desktop and not the app windows further down. A DWM thumbnail itself can't
    /// be blurred, which is why the old "blurred background" never was (issue #17).
    /// </summary>
    internal sealed class BackdropWindow : Window
    {
        private readonly DesktopCaptureManager desktop = new DesktopCaptureManager();
        private IntPtr hwnd;

        public BackdropWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Black;
            Title = "WindowScatter Backdrop";
            Left = -32000;
            Top = -32000;
            Width = 100;
            Height = 100;
        }

        public void Initialize()
        {
            hwnd = new WindowInteropHelper(this).EnsureHandle();
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
            int corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttributeInt(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }

        /// <summary>Covers the monitor, directly under <paramref name="overlay"/>. False if the desktop can't be captured.</summary>
        public bool ShowUnder(IntPtr overlay, MonitorHelper.MonitorBounds monitor, double dpiScale)
        {
            Width = monitor.Width / dpiScale;
            Height = monitor.Height / dpiScale;
            if (!IsVisible) Show();
            SetWindowPos(hwnd, HWND_TOPMOST, monitor.Left, monitor.Top, monitor.Width, monitor.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            SetWindowPos(hwnd, HWND_TOPMOST, monitor.Left, monitor.Top, monitor.Width, monitor.Height, SWP_NOACTIVATE);
            if (!desktop.Capture(hwnd, monitor))
            {
                HideBackdrop();
                return false;
            }
            KeepUnder(overlay);
            return true;
        }

        /// <summary>Re-stacks the backdrop directly below the overlay.</summary>
        public void KeepUnder(IntPtr overlay)
        {
            if (IsVisible)
                SetWindowPos(hwnd, overlay, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public void HideBackdrop()
        {
            desktop.Cleanup();
            if (IsVisible) Hide();
        }
    }
}
