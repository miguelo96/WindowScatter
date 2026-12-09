using System;
using System.Windows.Controls;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal sealed class WindowInfo
    {
        public IntPtr Handle;
        public string Title = string.Empty;
        public string ProcessName = string.Empty;

        /// <summary>Visible frame, relative to the target monitor (physical px).</summary>
        public RECT FrameRect;

        /// <summary>
        /// The visible frame inside the full window rect (which includes the
        /// invisible resize borders), i.e. the DWM thumbnail source rect. Using it
        /// makes the thumbnail line up exactly with the real window at the start
        /// and end of the animation instead of being squeezed by ~7px borders.
        /// </summary>
        public RECT SourceRect;

        public int Width => FrameRect.Width;
        public int Height => FrameRect.Height;
    }

    /// <summary>A rectangle in physical pixels relative to the overlay's monitor.</summary>
    internal struct ThumbRect
    {
        public double X, Y, W, H;

        public ThumbRect(double x, double y, double w, double h) { X = x; Y = y; W = w; H = h; }

        public double CenterX => X + W / 2;
        public double CenterY => Y + H / 2;

        /// <summary>Same center, scaled size.</summary>
        public ThumbRect Scaled(double s) => new ThumbRect(CenterX - W * s / 2, CenterY - H * s / 2, W * s, H * s);

        public static ThumbRect Lerp(ThumbRect a, ThumbRect b, double t) => new ThumbRect(
            a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
            a.W + (b.W - a.W) * t, a.H + (b.H - a.H) * t);
    }

    internal sealed class WindowThumb
    {
        public WindowInfo Window = null!;
        public IntPtr WindowHandle => Window.Handle;

        /// <summary>DWM thumbnail handle. Read by the animation thread.</summary>
        public volatile IntPtr ThumbnailHandle;

        /// <summary>Set when the thumbnail is a rounded composition visual (see ThumbnailCompositor).</summary>
        public volatile ThumbnailCompositor.Entry? Composed;

        /// <summary>Where the real window is.</summary>
        public ThumbRect Original;
        /// <summary>Where the thumbnail sits in the overview.</summary>
        public ThumbRect Slot;

        // Written by the animation thread, read by the UI thread once it settles.
        public ThumbRect Current;
        public ThumbRect AnimFrom;
        public ThumbRect AnimTo;
        /// <summary>Pops in (overshoot + fade) instead of moving; set per animation.</summary>
        public volatile bool AnimPop;
        /// <summary>Fades out (quickly) or in while moving; set per animation.</summary>
        public volatile ThumbFade AnimFade;

        /// <summary>DWM opacity (dimmed when filtered out).</summary>
        public volatile byte Opacity = 255;

        /// <summary>The opacity last sent to DWM (mid-fade it differs from <see cref="Opacity"/>).</summary>
        public volatile byte ShownOpacity = 255;
        public byte AnimFromOpacity;

        public bool MatchesFilter = true;

        // WPF elements: hit target on the overlay, decorations on the chrome window.
        public Border ClickTarget = null!;
        public Border Highlight = null!;
        public Border Label = null!;
        public Border CloseButton = null!; // the visible × (chrome window)
        public Border CloseTarget = null!; // its click target (overlay)
        public Image LabelIcon = null!;
    }

    internal enum ThumbFade { None, Out, In }

    internal sealed class WindowLayout
    {
        public WindowInfo Window = null!;
        public double X, Y, Width, Height;
    }
}
