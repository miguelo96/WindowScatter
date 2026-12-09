using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Keeps a live wallpaper (Wallpaper Engine, Lively) animating behind the overview.
    ///
    /// Those apps pause while any window is maximized, whether or not it's covered:
    /// with a maximized browser behind it, the overview showed a frozen wallpaper.
    /// (A fullscreen window is no problem: that rule only applies while it has focus,
    /// and the overview takes the focus.) While the overview is open, maximized
    /// windows under it have their "maximized" flag (WS_MAXIMIZE) cleared; their size
    /// and position don't change, so nothing visibly moves. The flag goes back when the
    /// overview closes, and the list is kept on disk so a crash or kill can't leave a
    /// window un-flagged: the next start puts the flags back.
    ///
    /// Changing another app's window style makes Windows send it a message and wait,
    /// so all of this runs on a background queue and skips hung windows; the overlay
    /// never waits for it.
    /// </summary>
    internal sealed class WallpaperKeeper
    {
        private static readonly string[] LiveWallpaperProcesses = { "wallpaper32", "wallpaper64", "Lively" };
        private const int WS_MAXIMIZE = 0x01000000;

        private static readonly string StatePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowScatter", "unmaximized.txt");

        private readonly object gate = new object();
        private Task queue = Task.CompletedTask;
        // Only touched on the queue.
        private readonly List<(IntPtr Handle, RECT Rect)> cleared = new List<(IntPtr, RECT)>();

        /// <summary>Clears the maximized flag of these windows if a live wallpaper app is running.</summary>
        public void Release(IEnumerable<IntPtr> windows)
        {
            var list = windows.ToArray();
            Enqueue(() =>
            {
                if (list.Length == 0 || !LiveWallpaperRunning()) return;
                foreach (var h in list)
                {
                    if (!IsWindow(h) || !IsZoomed(h) || IsHungAppWindow(h)) continue;
                    if (cleared.Any(c => c.Handle == h) || !GetWindowRect(h, out RECT rect)) continue;
                    int style = GetWindowLong(h, GWL_STYLE);
                    SetWindowLong(h, GWL_STYLE, style & ~WS_MAXIMIZE);
                    if (IsZoomed(h)) continue; // refused (e.g. an elevated window)
                    cleared.Add((h, rect));
                }
                Save();
            });
        }

        /// <summary>Puts every cleared flag back.</summary>
        public void Restore() => Enqueue(RestoreAll);

        /// <summary>Waits for queued work (used on exit).</summary>
        public void Flush(int timeoutMs)
        {
            Task t;
            lock (gate) t = queue;
            try { t.Wait(timeoutMs); }
            catch (Exception ex) { Log.Error("Waiting for wallpaper restore", ex); }
        }

        /// <summary>After a crash or kill: restore flags recorded by the previous run.</summary>
        public void RecoverFromPreviousRun()
        {
            Enqueue(() =>
            {
                if (!File.Exists(StatePath)) return;
                foreach (var line in File.ReadAllLines(StatePath))
                {
                    var p = line.Split(' ');
                    if (p.Length == 5 && long.TryParse(p[0], out long h) &&
                        int.TryParse(p[1], out int l) && int.TryParse(p[2], out int t) &&
                        int.TryParse(p[3], out int r) && int.TryParse(p[4], out int b))
                        cleared.Add((new IntPtr(h), new RECT { Left = l, Top = t, Right = r, Bottom = b }));
                }
                if (cleared.Count > 0) Log.Info($"Restoring the maximized state of {cleared.Count} window(s) after an unclean exit");
                RestoreAll();
            });
        }

        private void RestoreAll()
        {
            foreach (var (h, rect) in cleared)
            {
                // Only if it's still the same window, still exactly where it was: a
                // handle can be reused, and a window that was moved meanwhile must not
                // suddenly count as maximized.
                if (!IsWindow(h) || IsZoomed(h) || IsHungAppWindow(h)) continue;
                if (!GetWindowRect(h, out RECT now) || now.Left != rect.Left || now.Top != rect.Top ||
                    now.Right != rect.Right || now.Bottom != rect.Bottom) continue;
                SetWindowLong(h, GWL_STYLE, GetWindowLong(h, GWL_STYLE) | WS_MAXIMIZE);
            }
            cleared.Clear();
            Save();
        }

        private void Save()
        {
            try
            {
                if (cleared.Count == 0)
                {
                    if (File.Exists(StatePath)) File.Delete(StatePath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
                File.WriteAllLines(StatePath, cleared.Select(c =>
                    $"{c.Handle.ToInt64()} {c.Rect.Left} {c.Rect.Top} {c.Rect.Right} {c.Rect.Bottom}"));
            }
            catch (Exception ex)
            {
                Log.Error("Saving unmaximized window list", ex);
            }
        }

        private static bool LiveWallpaperRunning()
        {
            foreach (var name in LiveWallpaperProcesses)
            {
                var procs = Process.GetProcessesByName(name);
                bool found = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (found) return true;
            }
            return false;
        }

        private void Enqueue(Action action)
        {
            lock (gate)
            {
                queue = queue.ContinueWith(_ =>
                {
                    try { action(); }
                    catch (Exception ex) { Log.Error("Wallpaper keeper", ex); }
                }, TaskScheduler.Default);
            }
        }
    }
}
