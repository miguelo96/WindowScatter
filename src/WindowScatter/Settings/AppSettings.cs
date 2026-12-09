using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowScatter
{
    public class AppSettings
    {
        // Defaults (also what invalid values fall back to): tuned to look like
        // macOS Mission Control.
        internal const string DefaultHighlightColor = "#0A84FF";
        internal const double DefaultBackgroundDim = 0.3;
        internal const double DefaultCornerRadius = 16;

        public string Hotkey { get; set; } = "Win+W";

        /// <summary>Shows only the windows of the app you're in; "" turns it off.</summary>
        public string AppWindowsHotkey { get; set; } = "Win+Shift+W";
        public bool EnableHotCorners { get; set; } = true;
        public string HotCornerPosition { get; set; } = "TopLeft";
        public int HotCornerDelay { get; set; } = 500;

        /// <summary>Hot corner does nothing while a fullscreen app (game, video) is in front.</summary>
        public bool DisableHotCornerInFullscreen { get; set; } = true;

        /// <summary>Duration of the scatter animation, in seconds.</summary>
        public double AnimationSpeed { get; set; } = 0.25;

        /// <summary>Duration of the return animation, in seconds; null = same as <see cref="AnimationSpeed"/>.</summary>
        public double? ReturnAnimationSpeed { get; set; }

        [JsonIgnore]
        public double ReturnDuration => ReturnAnimationSpeed ?? AnimationSpeed;

        /// <summary>
        /// Color of the selection ring and its glow: a name ("White", "DodgerBlue"),
        /// "#RRGGBB" / "#AARRGGBB", or "Accent" for the Windows accent color.
        /// </summary>
        public string HighlightColor { get; set; } = DefaultHighlightColor;

        /// <summary>A soft glow of the highlight color around the selection ring.</summary>
        public bool HighlightGlow { get; set; } = false;

        /// <summary>
        /// Rounded thumbnail corners, like Windows 11's windows. Uses an undocumented
        /// Windows function; where it's missing, thumbnails stay square.
        /// </summary>
        public bool RoundedCorners { get; set; } = true;

        /// <summary>
        /// Radius of the rounded thumbnail corners, in pixels at 100% scaling (1 to 24).
        /// 8 is Windows 11's own window radius. The selection ring follows it.
        /// </summary>
        public double CornerRadius { get; set; } = DefaultCornerRadius;

        /// <summary>
        /// With the blurred background: how blurred it is, from 0 (sharp) to 1 (Windows'
        /// full blur). Below 1 the sharp desktop is mixed back in over the blur; Windows'
        /// blur-behind has a fixed radius, so this can't go past it.
        /// </summary>
        public double BlurStrength { get; set; } = 1.0;

        /// <summary>How much the desktop is darkened behind the thumbnails (0 = none, 1 = black).</summary>
        public double BackgroundDim { get; set; } = DefaultBackgroundDim;

        public bool ShowWindowTitles { get; set; } = true;

        /// <summary>Put the window you were using in the middle of the overview.</summary>
        public bool CenterActiveWindow { get; set; } = true;

        /// <summary>"Dim" darkens the desktop behind the thumbnails, "Blur" blurs it (and dims by BackgroundDim).</summary>
        public string BackgroundStyle { get; set; } = "Dim";

        [System.Text.Json.Serialization.JsonIgnore]
        public bool BlurBackground => BackgroundStyle == "Blur";

        /// <summary>
        /// Keep a live wallpaper (Wallpaper Engine, Lively) animating behind the overview
        /// even when a maximized window would normally pause it.
        /// </summary>
        public bool KeepWallpaperAnimating { get; set; } = true;

        /// <summary>Once a day, ask GitHub whether there's a newer release and say so in the tray.</summary>
        public bool CheckForUpdates { get; set; } = true;

        /// <summary>Launch automatically at logon (HKCU Run key). Applied on startup.</summary>
        public bool RunOnStartup { get; set; } = false;

        public static readonly string[] CornerNames = { "TopLeft", "TopRight", "BottomLeft", "BottomRight" };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            // Keep "Win+W" readable instead of "Win+W".
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>
        /// settings.json next to the executable (portable), unless that folder is
        /// not writable (e.g. Program Files), in which case %APPDATA%\WindowScatter.
        /// </summary>
        public static string SettingsPath { get; } = ResolveSettingsPath();

        private static string ResolveSettingsPath()
        {
            string local = Path.Combine(AppContext.BaseDirectory, "settings.json");
            if (File.Exists(local) || IsDirectoryWritable(AppContext.BaseDirectory))
                return local;

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowScatter");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }

        private static bool IsDirectoryWritable(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Loads settings. A missing file is created with defaults; a file that
        /// fails to parse is left untouched (previously it was silently
        /// overwritten with defaults, destroying the user's edits).
        /// </summary>
        public static AppSettings Load(bool writeBack = false)
        {
            AppSettings? settings = null;
            bool exists = File.Exists(SettingsPath);

            if (exists)
            {
                try
                {
                    settings = Parse(ReadShared(SettingsPath));
                }
                catch (Exception ex)
                {
                    Log.Error($"settings.json is invalid, using defaults (file left as is)", ex);
                    return new AppSettings().Normalize();
                }
            }

            settings = (settings ?? new AppSettings()).Normalize();

            // Fill in keys added by newer versions so they're discoverable.
            if (!exists || writeBack)
                settings.Save();

            return settings;
        }

        /// <summary>For live reloads: null when the file is missing or invalid, so the caller keeps what it has.</summary>
        public static AppSettings? TryLoadExisting(out string? error)
        {
            error = null;
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                return Parse(ReadShared(SettingsPath))?.Normalize();
            }
            catch (Exception ex)
            {
                error = ex is JsonException je ? $"line {je.LineNumber + 1}: {je.Message.Split('.')[0]}" : ex.Message;
                Log.Error("Reloading settings.json", ex);
                return null;
            }
        }

        private static string ReadShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }

        /// <summary>Deserializes settings.json text (not normalized). Throws on invalid JSON.</summary>
        internal static AppSettings? Parse(string json) =>
            JsonSerializer.Deserialize<AppSettings>(StripLeadingZeros(json), JsonOptions);

        /// <summary>
        /// JSON forbids leading zeros ("HotCornerDelay": 000 made the whole file
        /// invalid); drop them from number values instead of rejecting the file.
        /// </summary>
        internal static string StripLeadingZeros(string json) =>
            System.Text.RegularExpressions.Regex.Replace(json, @"(?<=[:\[,]\s*-?)0+(?=\d)", "");

        /// <summary>Clamps out-of-range values instead of letting them break the app.</summary>
        public AppSettings Normalize()
        {
            if (string.IsNullOrWhiteSpace(Hotkey) || !HotkeyParser.TryParse(Hotkey, out _))
            {
                Log.Info($"Invalid hotkey '{Hotkey}', falling back to Win+W");
                Hotkey = "Win+W";
            }

            AppWindowsHotkey = AppWindowsHotkey?.Trim() ?? "";
            if (AppWindowsHotkey.Length > 0 && !HotkeyParser.TryParse(AppWindowsHotkey, out _))
            {
                Log.Info($"Invalid AppWindowsHotkey '{AppWindowsHotkey}', turning it off");
                AppWindowsHotkey = "";
            }
            if (AppWindowsHotkey.Length > 0 && HotkeyParser.TryParse(AppWindowsHotkey, out var appKey)
                && HotkeyParser.TryParse(Hotkey, out var mainKey)
                && appKey.Modifiers == mainKey.Modifiers && appKey.VirtualKeyCode == mainKey.VirtualKeyCode)
                AppWindowsHotkey = ""; // same as the main hotkey

            string? corner = Array.Find(CornerNames, c => string.Equals(c, HotCornerPosition?.Trim(), StringComparison.OrdinalIgnoreCase));
            HotCornerPosition = corner ?? "TopLeft";

            HotCornerDelay = Math.Clamp(HotCornerDelay, 0, 10000);
            BackgroundStyle = string.Equals(BackgroundStyle?.Trim(), "Blur", StringComparison.OrdinalIgnoreCase) ? "Blur" : "Dim";
            if (double.IsNaN(AnimationSpeed)) AnimationSpeed = 0.25;
            AnimationSpeed = Math.Clamp(AnimationSpeed, 0.0, 3.0);
            if (ReturnAnimationSpeed is double r)
                ReturnAnimationSpeed = double.IsNaN(r) ? null : Math.Clamp(r, 0.0, 3.0);
            if (string.IsNullOrWhiteSpace(HighlightColor) || ParseColor(HighlightColor) == null)
            {
                Log.Info($"Invalid HighlightColor '{HighlightColor}', using {DefaultHighlightColor}");
                HighlightColor = DefaultHighlightColor;
            }
            if (double.IsNaN(BackgroundDim)) BackgroundDim = DefaultBackgroundDim;
            BackgroundDim = Math.Clamp(BackgroundDim, 0.0, 1.0);
            if (double.IsNaN(BlurStrength)) BlurStrength = 1.0;
            BlurStrength = Math.Clamp(BlurStrength, 0.0, 1.0);
            if (double.IsNaN(CornerRadius)) CornerRadius = DefaultCornerRadius;
            CornerRadius = Math.Clamp(CornerRadius, 1, 24);
            return this;
        }

        /// <summary>The selection ring color (resolves "Accent" to the current accent color).</summary>
        public System.Windows.Media.Color ResolveHighlightColor() =>
            ParseColor(HighlightColor) ?? System.Windows.Media.Colors.White;

        internal static bool IsValidColor(string? text) => !string.IsNullOrWhiteSpace(text) && ParseColor(text) != null;

        private static System.Windows.Media.Color? ParseColor(string text)
        {
            text = text.Trim();
            if (string.Equals(text, "Accent", StringComparison.OrdinalIgnoreCase))
                return GetAccentColor();
            try
            {
                return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(text);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The Windows accent color (Settings > Personalization > Colors).</summary>
        private static System.Windows.Media.Color GetAccentColor()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (key?.GetValue("AccentColor") is int abgr)
                {
                    uint v = unchecked((uint)abgr);
                    return System.Windows.Media.Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Reading the accent color", ex);
            }
            return System.Windows.Media.Color.FromRgb(0x0A, 0x84, 0xFF);
        }

        public void Save()
        {
            try
            {
                string json = JsonSerializer.Serialize(this, JsonOptions);
                string tmp = SettingsPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, SettingsPath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Error("Failed to save settings", ex);
            }
        }

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "WindowScatter";

        /// <summary>
        /// Makes the registry match <see cref="RunOnStartup"/> so the app (including
        /// the plain .exe release) survives restarts.
        /// </summary>
        public void ApplyRunOnStartup()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exePath))
                    return;

                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key == null)
                    return;

                string wanted = "\"" + exePath + "\"";
                if (RunOnStartup)
                {
                    if (!string.Equals(key.GetValue(RunValueName) as string, wanted, StringComparison.OrdinalIgnoreCase))
                        key.SetValue(RunValueName, wanted);
                }
                else if (key.GetValue(RunValueName) != null)
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Failed to apply RunOnStartup", ex);
            }
        }
    }
}
