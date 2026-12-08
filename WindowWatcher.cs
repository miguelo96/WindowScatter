using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// While the overlay is open, notices top-level windows of other processes
    /// being shown, hidden, cloaked or destroyed, and raises <see cref="Changed"/>
    /// (debounced, on the UI thread) so the overview can add or drop thumbnails.
    ///
    /// A second, later check follows each burst: apps often show a window and
    /// only then give it a title or move it into place, and the enumerator skips
    /// untitled windows.
    /// </summary>
    internal sealed class WindowWatcher
    {
        private static readonly TimeSpan FirstCheck = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan FollowUpCheck = TimeSpan.FromMilliseconds(700);

        private readonly WinEventDelegate callback; // must outlive the hooks
        private readonly DispatcherTimer first;
        private readonly DispatcherTimer followUp;
        private IntPtr showHideHook, cloakHook, foregroundHook;

        // Windows that appeared recently, so activating one of those (a newly opened
        // window) isn't mistaken for the user switching to it from the taskbar.
        private readonly Dictionary<IntPtr, long> shownAt = new Dictionary<IntPtr, long>();
        private static readonly long RecentTicks = Stopwatch.Frequency * 3;

        public event Action? Changed;

        /// <summary>Another process's window became the foreground window (immediate, UI thread).</summary>
        public event Action<IntPtr>? ForegroundChanged;

        public WindowWatcher(Dispatcher dispatcher)
        {
            callback = OnWinEvent;
            first = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = FirstCheck };
            followUp = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = FollowUpCheck };
            first.Tick += (_, _) => { first.Stop(); Changed?.Invoke(); };
            followUp.Tick += (_, _) => { followUp.Stop(); Changed?.Invoke(); };
        }

        public bool IsRunning => showHideHook != IntPtr.Zero;

        /// <summary>Must be called on the UI thread: out-of-context hooks call back on the thread that set them.</summary>
        public void Start()
        {
            if (IsRunning) return;
            const uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
            showHideHook = SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE, IntPtr.Zero, callback, 0, 0, flags);
            cloakHook = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, callback, 0, 0, flags);
            foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, callback, 0, 0, flags);
            if (showHideHook == IntPtr.Zero)
                Log.Info("SetWinEventHook failed; windows opened while the overlay is up won't appear");
        }

        public void Stop()
        {
            if (showHideHook != IntPtr.Zero) UnhookWinEvent(showHideHook);
            if (cloakHook != IntPtr.Zero) UnhookWinEvent(cloakHook);
            if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
            showHideHook = cloakHook = foregroundHook = IntPtr.Zero;
            shownAt.Clear();
            first.Stop();
            followUp.Stop();
        }

        public bool WasJustShown(IntPtr hwnd) =>
            shownAt.TryGetValue(hwnd, out long t) && Stopwatch.GetTimestamp() - t < RecentTicks;

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            // Only whole top-level windows; controls, carets, menus and cursors fire
            // the same events constantly.
            if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != CHILDID_SELF) return;

            if (eventType == EVENT_SYSTEM_FOREGROUND)
            {
                ForegroundChanged?.Invoke(hwnd);
                return;
            }

            if (eventType != EVENT_OBJECT_DESTROY && GetAncestor(hwnd, GA_ROOT) != hwnd) return;

            if (eventType == EVENT_OBJECT_SHOW || eventType == EVENT_OBJECT_UNCLOAKED)
                shownAt[hwnd] = Stopwatch.GetTimestamp();

            // Restart both timers: settle after the burst of events, then look again.
            first.Stop();
            first.Start();
            followUp.Stop();
            followUp.Start();
        }
    }
}
