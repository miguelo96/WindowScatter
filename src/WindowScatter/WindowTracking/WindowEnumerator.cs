using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Lists the windows that Alt+Tab would show on a given monitor, top of the
    /// Z-order first.
    ///
    /// Filtering is structural (owner, tool-window and no-activate styles, cloaking,
    /// shell window classes, our own process) instead of by title substring: the
    /// old check hid any window whose title merely contained e.g. "program manager"
    /// or "windows input" (a browser tab, a document name).
    /// </summary>
    internal sealed class WindowEnumerator
    {
        public const int MaxWindows = 30;
        private const int MinSize = 50;

        private static readonly HashSet<string> ExcludedClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland",
        };

        private static readonly HashSet<string> ExcludedTitles = new HashSet<string>(StringComparer.Ordinal)
        {
            "NVIDIA GeForce Overlay", "Default IME", "MSCTFIME UI", "GDI+ Window",
        };

        private readonly uint ownProcessId = (uint)Environment.ProcessId;

        /// <summary>
        /// WindowScatter's own windows are left out (the overlay and its helpers),
        /// except this one: the settings window, which is a normal app window and
        /// would otherwise just vanish behind the overview.
        /// </summary>
        public static IntPtr ShownOwnWindow { get; set; }
        private readonly Dictionary<uint, string> processNames = new Dictionary<uint, string>();

        public List<WindowInfo> EnumerateVisibleWindows(MonitorHelper.MonitorBounds monitor)
        {
            var windows = new List<WindowInfo>();
            processNames.Clear(); // PIDs get reused; only cache within one pass

            EnumWindows((h, _) =>
            {
                try
                {
                    var info = TryCreate(h, monitor);
                    if (info != null)
                        windows.Add(info);
                }
                catch (Exception ex)
                {
                    Log.Error("Enumerating window", ex);
                }
                return windows.Count < MaxWindows;
            }, IntPtr.Zero);

            return windows;
        }

        /// <summary>Whether Alt+Tab would list this window (any monitor).</summary>
        public static bool IsSwitchable(IntPtr h)
        {
            if (!IsWindowVisible(h)) return false;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if ((ex & WS_EX_APPWINDOW) == 0 &&
                ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0 || GetWindow(h, GW_OWNER) != IntPtr.Zero))
                return false;
            if (IsCloaked(h)) return false;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId && h != ShownOwnWindow) return false;
            if (string.IsNullOrWhiteSpace(GetWindowTitle(h))) return false;
            return !ExcludedClasses.Contains(GetWindowClass(h));
        }

        private WindowInfo? TryCreate(IntPtr h, MonitorHelper.MonitorBounds monitor)
        {
            if (!IsWindowVisible(h) || IsIconic(h))
                return null;

            int ex = GetWindowLong(h, GWL_EXSTYLE);
            bool appWindow = (ex & WS_EX_APPWINDOW) != 0;
            if (!appWindow)
            {
                if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0)
                    return null;
                if (GetWindow(h, GW_OWNER) != IntPtr.Zero)
                    return null;
            }

            if (IsCloaked(h))
                return null;

            GetWindowThreadProcessId(h, out uint pid);
            if (pid == ownProcessId && h != ShownOwnWindow)
                return null;

            string title = GetWindowTitle(h);
            if (string.IsNullOrWhiteSpace(title) || ExcludedTitles.Contains(title))
                return null;

            if (ExcludedClasses.Contains(GetWindowClass(h)))
                return null;

            if (!GetWindowRect(h, out RECT windowRect) || !TryGetFrameBounds(h, out RECT frame))
                return null;

            if (frame.Width < MinSize || frame.Height < MinSize)
                return null;

            if (!MonitorHelper.IsWindowOnMonitor(frame, monitor))
                return null;

            return new WindowInfo
            {
                Handle = h,
                Title = title.Trim(),
                ProcessName = GetProcessName(pid),
                FrameRect = new RECT
                {
                    Left = frame.Left - monitor.Left,
                    Top = frame.Top - monitor.Top,
                    Right = frame.Right - monitor.Left,
                    Bottom = frame.Bottom - monitor.Top
                },
                SourceRect = new RECT
                {
                    Left = Math.Max(0, frame.Left - windowRect.Left),
                    Top = Math.Max(0, frame.Top - windowRect.Top),
                    Right = Math.Max(0, frame.Left - windowRect.Left) + frame.Width,
                    Bottom = Math.Max(0, frame.Top - windowRect.Top) + frame.Height
                }
            };
        }

        private string GetProcessName(uint pid)
        {
            if (processNames.TryGetValue(pid, out string? cached))
                return cached;

            string name = string.Empty;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                        name = Path.GetFileNameWithoutExtension(sb.ToString());
                }
                finally { CloseHandle(hProc); }
            }

            processNames[pid] = name;
            return name;
        }
    }
}
