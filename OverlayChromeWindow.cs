using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Transparent, click-through window owned by the overlay that draws the
    /// selection ring, window titles and the filter box.
    ///
    /// DWM thumbnails are always composited on top of their host window's own
    /// content. The overlay's background is itself a DWM thumbnail (the desktop),
    /// so anything WPF drew in the overlay - titles, the keyboard selection ring,
    /// the dim layer - was hidden underneath it. An owned window always sits
    /// above its owner, so decorations drawn here are visible.
    /// </summary>
    internal sealed class OverlayChromeWindow : Window
    {
        public Canvas Surface { get; }

        private readonly Border filterPill;
        private readonly TextBlock filterText;
        private readonly TextBlock filterCount;
        private IntPtr hwnd;

        public OverlayChromeWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            Title = "WindowScatter Chrome";

            Surface = new Canvas { Opacity = 0 };

            filterText = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            filterCount = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)),
                FontSize = 14,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = "", // Segoe MDL2 "search"
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = Brushes.White,
                FontSize = 16,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(filterText);
            row.Children.Add(filterCount);

            filterPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(215, 28, 28, 30)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(18, 9, 20, 9),
                Child = row,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 14, 0, 0),
                Visibility = Visibility.Collapsed,
            };

            var root = new Grid();
            root.Children.Add(Surface);
            root.Children.Add(filterPill);
            Content = root;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        public void AttachTo(IntPtr owner)
        {
            new WindowInteropHelper(this).Owner = owner;
        }

        /// <summary>Covers the given monitor rect (physical px) without taking focus.</summary>
        public void ShowOver(int left, int top, int width, int height, double dpiScale)
        {
            Left = left / dpiScale;
            Top = top / dpiScale;
            Width = width / dpiScale;
            Height = height / dpiScale;
            Surface.BeginAnimation(OpacityProperty, null);
            Surface.Opacity = 0;
            SetFilter(string.Empty, 0, 0);
            if (!IsVisible)
                Show();
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, HWND_TOPMOST, left, top, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                // Again after a possible DPI-change resize (mixed-DPI monitors).
                SetWindowPos(hwnd, HWND_TOPMOST, left, top, width, height, SWP_NOACTIVATE);
            }
        }

        public void FadeIn(double seconds)
        {
            var anim = new DoubleAnimation(1.0, TimeSpan.FromSeconds(Math.Max(0.01, seconds)))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            Surface.BeginAnimation(OpacityProperty, anim);
        }

        /// <summary>Hides decorations immediately (e.g. when the return animation starts).</summary>
        public void HideDecorations()
        {
            Surface.BeginAnimation(OpacityProperty, null);
            Surface.Opacity = 0;
            filterPill.Visibility = Visibility.Collapsed;
        }

        public void SetFilter(string text, int matches, int total)
        {
            if (string.IsNullOrEmpty(text))
            {
                filterPill.Visibility = Visibility.Collapsed;
                return;
            }
            filterText.Text = text;
            filterCount.Text = matches == 0 ? "no matches" : $"{matches} of {total}";
            filterPill.Visibility = Visibility.Visible;
        }

        public void HideChrome()
        {
            HideDecorations();
            Surface.Children.Clear();
            if (IsVisible)
                Hide();
        }
    }
}
