using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WindowScatter
{
    /// <summary>
    /// Every setting in one window (opened from the tray). Edits apply on Save,
    /// through the same path as the tray menu, so settings.json stays the source
    /// of truth and can still be edited by hand.
    ///
    /// Only the fields changed in the window are written: the sliders cover a
    /// narrower range than settings.json allows and snap to steps, so writing every
    /// field would quietly change hand-edited values (a 3000 ms delay, a 0.33 s
    /// animation) and undo edits made to the file while the window was open.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly Action<Action<AppSettings>> apply;
        private bool loaded;
        private Form shown = null!; // the form as it was loaded (or last applied)

        internal SettingsWindow(AppSettings current, Action<Action<AppSettings>> apply)
        {
            this.apply = apply;
            InitializeComponent();
            Icon = AppIcon.WindowIcon(); // same picture as the tray icon, in the title bar and taskbar
            Load(current);
            shown = ReadForm();
            loaded = true;
            UpdateLabels();
            UpdateColor();
            Validate();
        }

        private void Load(AppSettings s)
        {
            HotkeyBox.Text = s.Hotkey;
            AppHotkeyBox.Text = s.AppWindowsHotkey;

            HotCornerBox.IsChecked = s.EnableHotCorners;
            SelectByTag(CornerBox, s.HotCornerPosition);
            DelaySlider.Value = s.HotCornerDelay;
            FullscreenBox.IsChecked = s.DisableHotCornerInFullscreen;

            (s.BlurBackground ? BlurRadio : DimRadio).IsChecked = true;
            DimSlider.Value = s.BackgroundDim;
            BlurSlider.Value = s.BlurStrength;
            if (!SelectByTag(ColorBox, s.HighlightColor))
            {
                ColorBox.SelectedIndex = ColorBox.Items.Count - 1; // Custom
                CustomColorBox.Text = s.HighlightColor;
            }
            GlowBox.IsChecked = s.HighlightGlow;
            RoundedBox.IsChecked = s.RoundedCorners;
            RadiusSlider.Value = s.CornerRadius;
            TitlesBox.IsChecked = s.ShowWindowTitles;
            CenterBox.IsChecked = s.CenterActiveWindow;

            SpeedSlider.Value = s.AnimationSpeed;
            SameReturnBox.IsChecked = s.ReturnAnimationSpeed == null;
            ReturnSlider.Value = s.ReturnDuration;
            ReturnSlider.IsEnabled = s.ReturnAnimationSpeed != null;

            WallpaperBox.IsChecked = s.KeepWallpaperAnimating;
            UpdatesBox.IsChecked = s.CheckForUpdates;
            StartupBox.IsChecked = s.RunOnStartup;
        }

        private static bool SelectByTag(ComboBox box, string? tag)
        {
            foreach (var item in box.Items)
            {
                if (item is ComboBoxItem { Tag: string t } ci && t.Length > 0 &&
                    string.Equals(t, tag?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    box.SelectedItem = ci;
                    return true;
                }
            }
            return false;
        }

        private string SelectedColor =>
            ColorBox.SelectedItem is ComboBoxItem { Tag: string t } && t.Length > 0 ? t : CustomColorBox.Text.Trim();

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (ApplyChanges()) Close();
        }

        private void Apply_Click(object sender, RoutedEventArgs e) => ApplyChanges();

        /// <summary>What the window's controls say, in settings terms.</summary>
        private sealed record Form(
            string Hotkey, string AppHotkey, bool HotCorner, string Corner, int Delay, bool Fullscreen,
            bool Blur, double Dim, double BlurStrength, string Color, bool Glow, bool Rounded, double Radius,
            bool Titles, bool Center, double Speed, double? ReturnSpeed, bool Wallpaper, bool Updates, bool Startup);

        private Form ReadForm() => new(
            HotkeyBox.Text.Trim(),
            AppHotkeyBox.Text.Trim(),
            HotCornerBox.IsChecked == true,
            (CornerBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "TopLeft",
            (int)DelaySlider.Value,
            FullscreenBox.IsChecked == true,
            BlurRadio.IsChecked == true,
            Math.Round(DimSlider.Value, 2),
            Math.Round(BlurSlider.Value, 2),
            SelectedColor,
            GlowBox.IsChecked == true,
            RoundedBox.IsChecked == true,
            Math.Round(RadiusSlider.Value),
            TitlesBox.IsChecked == true,
            CenterBox.IsChecked == true,
            Math.Round(SpeedSlider.Value, 2),
            SameReturnBox.IsChecked == true ? null : Math.Round(ReturnSlider.Value, 2),
            WallpaperBox.IsChecked == true,
            UpdatesBox.IsChecked == true,
            StartupBox.IsChecked == true);

        /// <summary>Writes what was changed in the window to the settings (live, like the tray menu). False if something is invalid.</summary>
        private bool ApplyChanges()
        {
            if (!Validate()) return false;

            var was = shown;
            var f = ReadForm();
            apply(s =>
            {
                if (f.Hotkey != was.Hotkey) s.Hotkey = f.Hotkey;
                if (f.AppHotkey != was.AppHotkey) s.AppWindowsHotkey = f.AppHotkey;
                if (f.HotCorner != was.HotCorner) s.EnableHotCorners = f.HotCorner;
                if (f.Corner != was.Corner) s.HotCornerPosition = f.Corner;
                if (f.Delay != was.Delay) s.HotCornerDelay = f.Delay;
                if (f.Fullscreen != was.Fullscreen) s.DisableHotCornerInFullscreen = f.Fullscreen;
                if (f.Blur != was.Blur) s.BackgroundStyle = f.Blur ? "Blur" : "Dim";
                if (f.Dim != was.Dim) s.BackgroundDim = f.Dim;
                if (f.BlurStrength != was.BlurStrength) s.BlurStrength = f.BlurStrength;
                if (f.Color != was.Color) s.HighlightColor = f.Color;
                if (f.Glow != was.Glow) s.HighlightGlow = f.Glow;
                if (f.Rounded != was.Rounded) s.RoundedCorners = f.Rounded;
                if (f.Radius != was.Radius) s.CornerRadius = f.Radius;
                if (f.Titles != was.Titles) s.ShowWindowTitles = f.Titles;
                if (f.Center != was.Center) s.CenterActiveWindow = f.Center;
                if (f.Speed != was.Speed) s.AnimationSpeed = f.Speed;
                if (f.ReturnSpeed != was.ReturnSpeed) s.ReturnAnimationSpeed = f.ReturnSpeed;
                if (f.Wallpaper != was.Wallpaper) s.KeepWallpaperAnimating = f.Wallpaper;
                if (f.Updates != was.Updates) s.CheckForUpdates = f.Updates;
                if (f.Startup != was.Startup) s.RunOnStartup = f.Startup;
            });
            shown = f; // Apply, then more edits: only those go out next time
            return true;
        }

        // Escape cancels even from a text box (the Fluent TextBox keeps Escape from reaching IsCancel).
        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(AppSettings.SettingsPath) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Opening settings file", ex); }
        }

        private void Hotkey_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (loaded) Validate();
        }

        private void Color_Changed(object sender, RoutedEventArgs e)
        {
            if (!loaded) return;
            UpdateColor();
            Validate();
        }

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (loaded) UpdateLabels();
        }

        private void SameReturn_Changed(object sender, RoutedEventArgs e)
        {
            if (!loaded) return;
            ReturnSlider.IsEnabled = SameReturnBox.IsChecked != true;
            if (SameReturnBox.IsChecked == true) ReturnSlider.Value = SpeedSlider.Value;
            UpdateLabels();
        }

        private void UpdateLabels()
        {
            DelayLabel.Text = $"Delay: {DelaySlider.Value:0} ms";
            DimLabel.Text = $"Darken: {DimSlider.Value * 100:0}%";
            BlurLabel.Text = $"Blur strength: {BlurSlider.Value * 100:0}%";
            RadiusLabel.Text = $"Corner radius: {RadiusSlider.Value:0} px";
            SpeedLabel.Text = $"Scatter: {Seconds(SpeedSlider.Value)}";
            if (SameReturnBox.IsChecked == true) ReturnSlider.Value = SpeedSlider.Value;
            ReturnLabel.Text = $"Return: {Seconds(ReturnSlider.Value)}";
        }

        private static string Seconds(double s) =>
            s <= 0 ? "instant" : s.ToString("0.00 s", CultureInfo.CurrentCulture);

        private void UpdateColor()
        {
            bool custom = !(ColorBox.SelectedItem is ComboBoxItem { Tag: string t } && t.Length > 0);
            CustomColorBox.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            var test = new AppSettings { HighlightColor = SelectedColor };
            ColorSwatch.Background = new SolidColorBrush(test.ResolveHighlightColor());
        }

        /// <summary>Shows what's wrong under each field; false if Save must wait.</summary>
        private bool Validate()
        {
            bool ok = true;

            bool mainOk = HotkeyParser.TryParse(HotkeyBox.Text, out var main);
            HotkeyError.Text = mainOk ? "For example Win+W, Ctrl+Alt+Space or F13." : "Not a valid shortcut. For example Win+W, Ctrl+Alt+Space or F13.";
            ok &= mainOk;

            string app = AppHotkeyBox.Text.Trim();
            string appError = "";
            if (app.Length > 0)
            {
                if (!HotkeyParser.TryParse(app, out var appKey)) appError = "Not a valid shortcut.";
                else if (mainOk && appKey.Modifiers == main.Modifiers && appKey.VirtualKeyCode == main.VirtualKeyCode) appError = "Same as the overview shortcut.";
            }
            AppHotkeyError.Text = appError.Length > 0 ? appError : "Leave empty to turn it off.";
            ok &= appError.Length == 0;

            bool colorOk = AppSettings.IsValidColor(SelectedColor);
            ColorError.Visibility = colorOk && CustomColorBox.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            ColorError.Text = colorOk ? "A color name like DodgerBlue, or #RRGGBB." : "Not a color. Use a name like DodgerBlue, or #RRGGBB.";
            ok &= colorOk;

            SaveButton.IsEnabled = ApplyButton.IsEnabled = ok;
            return ok;
        }
    }
}
