using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Owns the DWM thumbnails and their WPF companions: an invisible hit target
    /// on the overlay (input) and a highlight ring + title label on the chrome
    /// window (visuals). All methods run on the UI thread except
    /// <see cref="PushToDwm"/>, which the animation thread calls every frame.
    /// </summary>
    internal sealed class ThumbnailManager
    {
        private static readonly Brush LabelBackground = new SolidColorBrush(Color.FromArgb(200, 24, 24, 26));
        private static readonly Brush DimmedLabelBackground = new SolidColorBrush(Color.FromArgb(110, 24, 24, 26));
        private static readonly Brush CloseBackground = new SolidColorBrush(Color.FromRgb(232, 17, 35)); // Windows close-button red
        private static readonly Brush CloseBorder = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));

        private readonly IntPtr ownerHwnd;
        private readonly Canvas hitCanvas;
        private readonly Canvas chromeCanvas;
        private readonly List<WindowThumb> thumbs = new List<WindowThumb>();
        // Windows that aren't part of this overview (current-app mode): still registered
        // with DWM, in their place in the stacking order, so they can shrink away when it
        // opens and come back when it closes; no hit target, title or ring.
        private readonly List<WindowThumb> backstage = new List<WindowThumb>();
        private double dpiScale = 1.0;
        private Color highlightColor = Colors.White;
        private bool highlightGlow = true;
        private Brush highlightBrush = Brushes.White;
        private bool showTitles = true;
        private bool interactive;
        private const double CloseSize = 24;
        private static readonly Geometry CrossGeometry = Geometry.Parse("M1,1 L9,9 M9,1 L1,9"); // 1 px margin so the 2 px stroke is inside the measured box and centers exactly

        // Selection ring around a thumbnail (the close button sits on its corner).
        private const double RingGap = 6, RingThickness = 3, SquareRingRadius = 9;
        private double ringRadius = SquareRingRadius;

        // Rounded corners (radius in DIPs, from the settings).
        private double cornerRadiusDip = 8;
        private bool roundedCorners;
        private bool compositorTried;
        private ThumbnailCompositor? compositor;
        private static volatile float cornerRadiusPx; // read by PushToDwm on the animation thread

        public event Action<WindowThumb, MouseButton>? ThumbClicked;
        public event Action<WindowThumb>? ThumbHovered;
        public event Action<WindowThumb>? CloseClicked;

        public IReadOnlyList<WindowThumb> Thumbs => thumbs;

        /// <summary>Immutable copy for the animation thread (never hand it the live list).</summary>
        public WindowThumb[] Snapshot() => thumbs.ToArray();

        public IReadOnlyList<WindowThumb> Backstage => backstage;

        /// <summary>Takes a thumbnail out of the overview but keeps it registered (see <see cref="Backstage"/>).</summary>
        public void SendBackstage(WindowThumb thumb)
        {
            if (!thumbs.Remove(thumb)) return;
            RemoveElements(thumb);
            backstage.Add(thumb);
        }

        /// <summary>Unregisters a backstage thumbnail whose window has gone.</summary>
        public void DropBackstage(WindowThumb thumb)
        {
            if (!backstage.Remove(thumb)) return;
            Unregister(thumb);
        }

        static ThumbnailManager()
        {
            LabelBackground.Freeze();
            DimmedLabelBackground.Freeze();
            CloseBackground.Freeze();
            CloseBorder.Freeze();
        }

        public ThumbnailManager(IntPtr ownerHwnd, Canvas hitCanvas, Canvas chromeCanvas)
        {
            this.ownerHwnd = ownerHwnd;
            this.hitCanvas = hitCanvas;
            this.chromeCanvas = chromeCanvas;
        }

        /// <summary>
        /// Registers one DWM thumbnail per layout, in the given order (first =
        /// bottom-most: DWM stacks thumbnails in registration order). Thumbnails
        /// start exactly over their real windows.
        /// </summary>
        public void Register(IEnumerable<WindowLayout> layoutsBottomToTop, double dpiScale, bool showTitles)
        {
            this.dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;
            this.showTitles = showTitles;
            cornerRadiusPx = (float)(cornerRadiusDip * this.dpiScale);

            foreach (var layout in layoutsBottomToTop)
                Add(layout);
        }

        /// <summary>
        /// Registers one more thumbnail on top of the others, starting over its real
        /// window. Also used for windows that open while the overlay is up.
        /// </summary>
        public WindowThumb? Add(WindowLayout layout, ThumbRect? start = null, byte? startOpacity = null)
        {
            var win = layout.Window;
            var (handle, composed) = RegisterThumbnail(win);
            if (handle == IntPtr.Zero)
                return null;

            var original = new ThumbRect(win.FrameRect.Left, win.FrameRect.Top, win.FrameRect.Width, win.FrameRect.Height);
            var thumb = new WindowThumb
            {
                Window = win,
                ThumbnailHandle = handle,
                Composed = composed,
                Original = original,
                Current = start ?? original,
                Slot = new ThumbRect(layout.X, layout.Y, layout.Width, layout.Height),
            };

            CreateElements(thumb);
            PushToDwm(thumb, startOpacity);
            thumbs.Add(thumb);
            return thumb;
        }

        /// <summary>Hides a thumbnail's title while it flies in; <see cref="SetInteractive"/> shows it again.</summary>
        public void HideLabel(WindowThumb thumb) => thumb.Label.Visibility = Visibility.Hidden;

        public bool Contains(IntPtr windowHandle)
        {
            foreach (var t in thumbs)
                if (t.WindowHandle == windowHandle) return true;
            return false;
        }

        private void CreateElements(WindowThumb thumb)
        {
            thumb.ClickTarget = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                IsHitTestVisible = false,
                Tag = thumb,
            };
            thumb.ClickTarget.MouseDown += ClickTarget_MouseDown;
            thumb.ClickTarget.MouseEnter += ClickTarget_MouseEnter;
            hitCanvas.Children.Add(thumb.ClickTarget);

            thumb.Highlight = new Border
            {
                BorderThickness = new Thickness(RingThickness),
                CornerRadius = new CornerRadius(ringRadius),
                Opacity = 0,
            };
            StyleHighlight(thumb.Highlight);
            chromeCanvas.Children.Add(thumb.Highlight);

            thumb.LabelIcon = new Image
            {
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            RenderOptions.SetBitmapScalingMode(thumb.LabelIcon, BitmapScalingMode.HighQuality);

            var text = new TextBlock
            {
                Text = thumb.Window.Title,
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(thumb.LabelIcon);
            row.Children.Add(text);

            thumb.Label = new Border
            {
                Background = LabelBackground,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 4, 10, 4),
                Child = row,
                Visibility = showTitles ? Visibility.Visible : Visibility.Collapsed,
            };
            chromeCanvas.Children.Add(thumb.Label);

            // × in the top-right corner of the selected (= hovered) thumbnail.
            thumb.CloseButton = new Border
            {
                Width = CloseSize,
                Height = CloseSize,
                CornerRadius = new CornerRadius(CloseSize / 2),
                Background = CloseBackground,
                BorderBrush = CloseBorder,
                BorderThickness = new Thickness(1),
                Opacity = 0,
                Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.6, Color = Colors.Black },
                // Drawn rather than a "✕" glyph, which sits below center in Segoe UI.
                Child = new System.Windows.Shapes.Path
                {
                    Data = CrossGeometry,
                    Stroke = Brushes.White,
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Panel.SetZIndex(thumb.CloseButton, 2);
            chromeCanvas.Children.Add(thumb.CloseButton);

            thumb.CloseTarget = new Border
            {
                Width = CloseSize,
                Height = CloseSize,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                IsHitTestVisible = false,
                ToolTip = "Close window",
                Tag = thumb,
            };
            thumb.CloseTarget.MouseDown += CloseTarget_MouseDown;
            thumb.CloseTarget.MouseEnter += ClickTarget_MouseEnter;
            Panel.SetZIndex(thumb.CloseTarget, 1); // above every thumbnail's click target
            hitCanvas.Children.Add(thumb.CloseTarget);

            PositionElements(thumb, thumb.Slot);
        }

        /// <summary>Sets the selection ring color; its glow takes the same color.</summary>
        public void SetHighlightColor(Color color, bool glow)
        {
            if (color == highlightColor && glow == highlightGlow) return;
            highlightColor = color;
            highlightGlow = glow;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(color.A * 0.92), color.R, color.G, color.B));
            brush.Freeze();
            highlightBrush = brush;
            foreach (var t in thumbs) StyleHighlight(t.Highlight);
        }

        private void StyleHighlight(Border ring)
        {
            ring.BorderBrush = highlightBrush;
            ring.Effect = highlightGlow
                ? new DropShadowEffect { BlurRadius = 20, ShadowDepth = 0, Opacity = 0.9, Color = highlightColor }
                : null;
        }

        /// <summary>Places the WPF companions of a thumbnail at a physical-px rect.</summary>
        private void PositionElements(WindowThumb thumb, ThumbRect r)
        {
            double x = r.X / dpiScale, y = r.Y / dpiScale, w = r.W / dpiScale, h = r.H / dpiScale;

            thumb.ClickTarget.Width = Math.Max(1, w);
            thumb.ClickTarget.Height = Math.Max(1, h);
            Canvas.SetLeft(thumb.ClickTarget, x);
            Canvas.SetTop(thumb.ClickTarget, y);

            thumb.Highlight.Width = w + RingGap * 2;
            thumb.Highlight.Height = h + RingGap * 2;
            Canvas.SetLeft(thumb.Highlight, x - RingGap);
            Canvas.SetTop(thumb.Highlight, y - RingGap);

            double maxLabel = Math.Max(160, w + 40);
            var text = (TextBlock)((StackPanel)thumb.Label.Child).Children[1];
            text.MaxWidth = Math.Max(60, maxLabel - 50);
            thumb.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double labelW = Math.Min(thumb.Label.DesiredSize.Width, maxLabel);
            Canvas.SetLeft(thumb.Label, x + (w - labelW) / 2);
            Canvas.SetTop(thumb.Label, y + h + 8);

            // Centered on the ring's rounded top-right corner: the point of the arc
            // (along the middle of its stroke) at 45 degrees.
            double arc = ringRadius - RingThickness / 2;
            double inset = RingThickness / 2 + arc * (1 - Math.Sqrt(0.5));
            double cx = x + w + RingGap - inset - CloseSize / 2, cy = y - RingGap + inset - CloseSize / 2;
            // Whole device pixels, so the disc and the × anti-alias the same on every side.
            cx = Math.Round(cx * dpiScale) / dpiScale;
            cy = Math.Round(cy * dpiScale) / dpiScale;
            Canvas.SetLeft(thumb.CloseButton, cx);
            Canvas.SetTop(thumb.CloseButton, cy);
            Canvas.SetLeft(thumb.CloseTarget, cx);
            Canvas.SetTop(thumb.CloseTarget, cy);
        }

        /// <summary>
        /// Sends the thumbnail's current rect/opacity to DWM (or, for a rounded one,
        /// to its composition visual). Thread-safe: called from the animation thread
        /// every frame.
        /// </summary>
        public static void PushToDwm(WindowThumb thumb, byte? opacityOverride = null)
        {
            IntPtr handle = thumb.ThumbnailHandle;
            if (handle == IntPtr.Zero) return;

            var r = thumb.Current;
            thumb.ShownOpacity = opacityOverride ?? thumb.Opacity;
            if (thumb.Composed is { } composed)
            {
                // Square while it lies over its window (maximized and fullscreen windows
                // have square corners, so round ones would show slivers of what's
                // behind), rounding in as it shrinks: fully round at 80% of the window.
                double shrink = thumb.Original.W > 0 ? 1 - r.W / thumb.Original.W : 1;
                float radius = cornerRadiusPx * (float)Math.Clamp(shrink / 0.2, 0, 1);
                ThumbnailCompositor.Instance?.Update(composed, r, opacityOverride ?? thumb.Opacity, radius);
                return;
            }

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                rcSource = thumb.Window.SourceRect,
                opacity = opacityOverride ?? thumb.Opacity,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            props.rcDestination.Left = (int)Math.Round(r.X);
            props.rcDestination.Top = (int)Math.Round(r.Y);
            props.rcDestination.Right = (int)Math.Round(r.X + r.W);
            props.rcDestination.Bottom = (int)Math.Round(r.Y + r.H);
            DwmUpdateThumbnailProperties(handle, ref props);
        }

        /// <summary>
        /// Rounded corners on or off, and their radius in DIPs; takes effect for
        /// thumbnails registered from now on (the next time the overview opens). Off,
        /// or if this Windows can't do them, thumbnails are plain DWM thumbnails with
        /// square corners. The selection ring is kept concentric with the corners.
        /// </summary>
        public void SetRoundedCorners(bool on, double radiusDip)
        {
            cornerRadiusDip = Math.Max(0, radiusDip);
            if (on && !compositorTried)
            {
                compositorTried = true;
                compositor = ThumbnailCompositor.TryCreate(ownerHwnd);
            }
            roundedCorners = on && compositor != null;
            // The ring's outer edge is RingGap outside the thumbnail, so this radius
            // puts its curve around the thumbnail's at an even distance.
            ringRadius = roundedCorners ? cornerRadiusDip + RingGap : SquareRingRadius;
        }

        /// <summary>Where rounded thumbnails go, or null while they're off (or unavailable).</summary>
        public ThumbnailCompositor? Compositor => roundedCorners ? compositor : null;

        /// <summary>A rounded composition thumbnail if enabled and possible, else a plain DWM one.</summary>
        private (IntPtr handle, ThumbnailCompositor.Entry? composed) RegisterThumbnail(WindowInfo source)
        {
            if (roundedCorners && compositor?.Add(source.Handle, source.SourceRect) is { } e)
                return (e.Thumbnail, e);
            return DwmRegisterThumbnail(ownerHwnd, source.Handle, out IntPtr h) == 0 && h != IntPtr.Zero ? (h, null) : (IntPtr.Zero, null);
        }

        private static void Unregister(WindowThumb thumb)
        {
            var composed = thumb.Composed;
            IntPtr h = thumb.ThumbnailHandle;
            thumb.ThumbnailHandle = IntPtr.Zero;
            thumb.Composed = null;
            if (composed != null) ThumbnailCompositor.Instance?.Remove(composed);
            else if (h != IntPtr.Zero) DwmUnregisterThumbnail(h);
        }

        /// <summary>Enables or disables hit targets (off while animating).</summary>
        public void SetInteractive(bool interactive)
        {
            this.interactive = interactive;
            foreach (var t in thumbs)
            {
                if (interactive)
                {
                    PositionElements(t, t.Current);
                    t.Label.Visibility = showTitles ? Visibility.Visible : Visibility.Collapsed;
                }
                t.ClickTarget.IsHitTestVisible = interactive;
                t.CloseTarget.IsHitTestVisible = interactive && t.CloseButton.Opacity > 0;
            }
        }

        public void SetSelected(WindowThumb? selected)
        {
            foreach (var t in thumbs)
            {
                bool on = ReferenceEquals(t, selected);
                t.Highlight.Opacity = on ? 1 : 0;
                Panel.SetZIndex(t.Label, on ? 1 : 0);
                t.CloseButton.Opacity = on ? 1 : 0;
                t.CloseTarget.IsHitTestVisible = on && interactive;
            }
        }

        /// <summary>
        /// Case-insensitive match on title and process name; every space-separated
        /// word must match. Non-matching thumbnails are dimmed, not removed, so the
        /// layout doesn't jump around while typing.
        /// </summary>
        public int ApplyFilter(string filter)
        {
            string[] words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int matches = 0;
            foreach (var t in thumbs)
            {
                bool match = words.All(w =>
                    t.Window.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    t.Window.ProcessName.Contains(w, StringComparison.OrdinalIgnoreCase));
                t.MatchesFilter = match;
                t.Opacity = match ? (byte)255 : (byte)70;
                t.Label.Background = match ? LabelBackground : DimmedLabelBackground;
                t.Label.Opacity = match ? 1 : 0.45;
                PushToDwm(t);
                if (match) matches++;
            }
            return matches;
        }

        /// <summary>
        /// DWM stacks thumbnails by registration order, not WPF Z-order, so
        /// re-register the chosen one to keep it on top during the return animation.
        /// </summary>
        public void BringToFront(WindowThumb thumb)
        {
            if (!thumbs.Remove(thumb)) return;
            thumbs.Add(thumb);

            if (thumb.Composed is { } composed)
            {
                compositor?.BringToFront(composed);
                return;
            }
            IntPtr old = thumb.ThumbnailHandle;
            if (DwmRegisterThumbnail(ownerHwnd, thumb.WindowHandle, out IntPtr fresh) == 0 && fresh != IntPtr.Zero)
            {
                thumb.ThumbnailHandle = fresh;
                PushToDwm(thumb);
                if (old != IntPtr.Zero) DwmUnregisterThumbnail(old);
            }
        }

        public void Remove(WindowThumb thumb)
        {
            if (!thumbs.Remove(thumb)) return;
            Unregister(thumb);
            RemoveElements(thumb);
        }

        private void RemoveElements(WindowThumb thumb)
        {
            hitCanvas.Children.Remove(thumb.ClickTarget);
            hitCanvas.Children.Remove(thumb.CloseTarget);
            chromeCanvas.Children.Remove(thumb.Highlight);
            chromeCanvas.Children.Remove(thumb.Label);
            chromeCanvas.Children.Remove(thumb.CloseButton);
        }

        public void Clear()
        {
            foreach (var t in thumbs.Concat(backstage))
                Unregister(t);
            thumbs.Clear();
            backstage.Clear();
            hitCanvas.Children.Clear();
            chromeCanvas.Children.Clear();
        }

        /// <summary>
        /// Fills in app icons next to the titles. Done after the animation has
        /// started (the animation runs on its own thread) so it never delays opening.
        /// </summary>
        public void LoadIcons(IEnumerable<WindowThumb>? only = null)
        {
            foreach (var t in (only ?? thumbs).ToArray())
            {
                if (t.LabelIcon.Source != null || !thumbs.Contains(t)) continue;
                try
                {
                    var icon = GetWindowIcon(t.WindowHandle);
                    if (icon != null)
                    {
                        t.LabelIcon.Source = icon;
                        t.LabelIcon.Visibility = Visibility.Visible;
                        PositionElements(t, t.ClickTarget.IsHitTestVisible ? t.Current : t.Slot);
                    }
                }
                catch (Exception ex)
                {
                    // The title still shows without an icon.
                    Log.Error("Loading window icon", ex);
                }
            }
        }

        private static ImageSource? GetWindowIcon(IntPtr hwnd)
        {
            IntPtr icon = IntPtr.Zero;
            foreach (int kind in new[] { ICON_SMALL2, ICON_SMALL, ICON_BIG })
            {
                // Abort-if-hung: a frozen app must not stall the overlay.
                if (SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)kind, IntPtr.Zero, SMTO_ABORTIFHUNG, 40, out icon) != IntPtr.Zero
                    && icon != IntPtr.Zero)
                    break;
                icon = IntPtr.Zero;
            }
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(hwnd, GCLP_HICONSM);
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(hwnd, GCLP_HICON);
            if (icon == IntPtr.Zero) return null;

            var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }

        private void ClickTarget_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border { Tag: WindowThumb thumb })
                ThumbClicked?.Invoke(thumb, e.ChangedButton);
            e.Handled = true;
        }

        private void CloseTarget_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && sender is Border { Tag: WindowThumb thumb })
                CloseClicked?.Invoke(thumb);
            e.Handled = true;
        }

        private void ClickTarget_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is Border { Tag: WindowThumb thumb })
                ThumbHovered?.Invoke(thumb);
        }
    }
}
