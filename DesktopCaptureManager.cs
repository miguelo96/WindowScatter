using System;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Shows the live desktop (wallpaper + icons) as the overlay background via
    /// a DWM thumbnail of the shell's desktop window. It is drawn over a black
    /// window background, so lowering its opacity dims it.
    ///
    /// With rounded thumbnails the window thumbnails are composition visuals, which
    /// DWM draws below the window's own DWM thumbnails; so then the desktop is a
    /// composition visual too (the first, so the bottom one), or it would cover them.
    /// </summary>
    internal sealed class DesktopCaptureManager
    {
        private IntPtr thumbnail = IntPtr.Zero;
        private ThumbnailCompositor? compositor;
        private ThumbnailCompositor.Entry? composed;
        private IntPtr cachedDesktopHwnd = IntPtr.Zero;
        private RECT monitorRect;
        private int bottomRows; // 0: the whole monitor; otherwise only its last rows

        public bool IsActive => thumbnail != IntPtr.Zero || composed != null;

        /// <summary>Captured as a composition visual (see the class remarks).</summary>
        public bool IsComposed => composed != null;

        /// <summary>
        /// Registers the desktop thumbnail for the given monitor (physical px), or
        /// only its bottom <paramref name="bottomRows"/> rows. Returns false if unavailable.
        /// With <paramref name="compositor"/> (rounded thumbnails on), it's added there.
        /// </summary>
        public bool Capture(IntPtr ownerHwnd, MonitorHelper.MonitorBounds monitor, int bottomRows = 0, ThumbnailCompositor? compositor = null)
        {
            Cleanup();
            this.bottomRows = bottomRows;
            if (ownerHwnd == IntPtr.Zero) return false;

            monitorRect = new RECT { Left = monitor.Left, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom };

            IntPtr desktop = GetDesktopWindowHandle();
            if (desktop == IntPtr.Zero) return false;

            if (compositor != null && GetWindowRect(desktop, out RECT deskRect))
            {
                monitorRect = new RECT
                {
                    Left = monitor.Left - deskRect.Left,
                    Top = monitor.Top - deskRect.Top,
                    Right = monitor.Right - deskRect.Left,
                    Bottom = monitor.Bottom - deskRect.Top,
                };
                composed = compositor.Add(desktop, Source());
                if (composed != null)
                {
                    this.compositor = compositor;
                    SetOpacity(255);
                    return true;
                }
                monitorRect = new RECT { Left = monitor.Left, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom };
            }

            if (DwmRegisterThumbnail(ownerHwnd, desktop, out IntPtr handle) != 0 || handle == IntPtr.Zero)
            {
                cachedDesktopHwnd = IntPtr.Zero;
                return false;
            }

            if (DwmQueryThumbnailSourceSize(handle, out SIZE size) != 0 || size.cx == 0 || size.cy == 0)
            {
                DwmUnregisterThumbnail(handle);
                cachedDesktopHwnd = IntPtr.Zero;
                return false;
            }

            // Source coordinates are relative to the desktop window, which starts at
            // the virtual screen's top-left: on a monitor left of or above the primary,
            // absolute coordinates picked the wrong part of the desktop.
            if (GetWindowRect(desktop, out RECT origin))
                monitorRect = new RECT
                {
                    Left = monitor.Left - origin.Left,
                    Top = monitor.Top - origin.Top,
                    Right = monitor.Right - origin.Left,
                    Bottom = monitor.Bottom - origin.Top,
                };

            thumbnail = handle;
            SetOpacity(255);
            return true;
        }

        /// <summary>Thread-safe; called from the animation thread to fade the dim in/out.</summary>
        public void SetOpacity(byte opacity)
        {
            var source = Source();
            if (composed is { } c)
            {
                compositor?.Update(c, new ThumbRect(0, 0, source.Width, source.Height), opacity, 0);
                return;
            }
            IntPtr h = thumbnail;
            if (h == IntPtr.Zero) return;

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new RECT { Left = 0, Top = 0, Right = source.Width, Bottom = source.Height },
                rcSource = source,
                opacity = opacity,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            DwmUpdateThumbnailProperties(h, ref props);
        }

        /// <summary>
        /// DWM rects are physical pixels: the source is the monitor's area of the
        /// (virtual-screen-sized) desktop window, the destination fills the overlay.
        /// </summary>
        private RECT Source()
        {
            var source = monitorRect;
            if (bottomRows > 0) source.Top = source.Bottom - bottomRows;
            return source;
        }

        public void Cleanup()
        {
            var c = composed;
            composed = null;
            if (c != null) compositor?.Remove(c);
            compositor = null;

            IntPtr h = thumbnail;
            thumbnail = IntPtr.Zero;
            if (h != IntPtr.Zero)
                DwmUnregisterThumbnail(h);
        }

        /// <summary>
        /// The window that paints wallpaper + icons: the WorkerW behind
        /// SHELLDLL_DefView, or Progman itself. Cached - the old code re-sent
        /// Progman's 0x052C "spawn WorkerW" message and walked every top-level
        /// window on each open.
        /// </summary>
        private IntPtr GetDesktopWindowHandle()
        {
            if (cachedDesktopHwnd != IntPtr.Zero && IsWindow(cachedDesktopHwnd))
                return cachedDesktopHwnd;

            IntPtr progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;

            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);

            IntPtr workerW = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    workerW = FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            cachedDesktopHwnd = workerW != IntPtr.Zero ? workerW : progman;
            return cachedDesktopHwnd;
        }
    }
}
