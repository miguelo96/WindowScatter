using System;
using System.Diagnostics;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Polls the cursor and fires when it dwells in the configured corner of
    /// whichever monitor it is on.
    ///
    /// After firing, the corner is disarmed until the cursor leaves it: the old
    /// 2s cooldown meant that dismissing the overlay with Esc while the mouse was
    /// still parked in the corner re-opened it half a second later.
    /// </summary>
    internal sealed class HotCornerManager
    {
        private const int CornerThreshold = 5;

        private readonly DispatcherTimer timer;
        private readonly Func<AppSettings> getSettings;
        private readonly Action onTriggered;
        private readonly Stopwatch dwell = new Stopwatch();
        private bool armed = true;

        public HotCornerManager(Func<AppSettings> getSettings, Action onTriggered)
        {
            this.getSettings = getSettings;
            this.onTriggered = onTriggered;
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += Timer_Tick;
        }

        /// <summary>Starts or stops polling to match the current settings.</summary>
        public void Refresh()
        {
            if (getSettings().EnableHotCorners)
            {
                if (!timer.IsEnabled) timer.Start();
            }
            else
            {
                Stop();
            }
        }

        public void Stop()
        {
            timer.Stop();
            dwell.Reset();
            armed = true;
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            var settings = getSettings();
            if (!GetCursorPos(out POINT cursor))
                return;

            var monitor = MonitorHelper.GetMonitorFromPoint(cursor.X, cursor.Y);
            if (!IsInCorner(cursor, monitor, settings.HotCornerPosition))
            {
                dwell.Reset();
                armed = true;
                return;
            }

            if (!armed)
                return;

            // Dragging something (a window, a file) into the corner isn't a request.
            if (IsMouseButtonDown())
            {
                dwell.Reset();
                return;
            }

            if (!dwell.IsRunning)
                dwell.Start();

            if (dwell.ElapsedMilliseconds < settings.HotCornerDelay)
                return;

            dwell.Reset();
            armed = false;

            if (settings.DisableHotCornerInFullscreen && IsFullscreenAppInFront(monitor))
                return;

            onTriggered();
        }

        private static bool IsMouseButtonDown() =>
            (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 ||
            (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0 ||
            (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;

        private static bool IsInCorner(POINT c, MonitorHelper.MonitorBounds m, string corner)
        {
            bool left = c.X <= m.Left + CornerThreshold;
            bool right = c.X >= m.Right - 1 - CornerThreshold;
            bool top = c.Y <= m.Top + CornerThreshold;
            bool bottom = c.Y >= m.Bottom - 1 - CornerThreshold;

            return corner switch
            {
                "TopLeft" => left && top,
                "TopRight" => right && top,
                "BottomLeft" => left && bottom,
                "BottomRight" => right && bottom,
                _ => false
            };
        }

        /// <summary>
        /// True when the foreground window covers the whole monitor (games,
        /// fullscreen video, presentations) - the hot corner is a common source of
        /// accidental triggers there.
        /// </summary>
        private static bool IsFullscreenAppInFront(MonitorHelper.MonitorBounds monitor)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            string cls = GetWindowClass(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd")
                return false;

            // A maximized window can cover the monitor too (auto-hide taskbar),
            // but that's normal desktop use, not a fullscreen app.
            if (IsZoomed(fg))
                return false;

            if (!GetWindowRect(fg, out RECT r)) return false;
            return r.Left <= monitor.Left && r.Top <= monitor.Top &&
                   r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
        }
    }
}
