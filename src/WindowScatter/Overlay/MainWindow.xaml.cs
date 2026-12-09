using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// The full-screen overlay. It is never closed, only shown and hidden; the
    /// app lives in the tray between uses.
    /// </summary>
    public partial class MainWindow : Window
    {
        private enum OverlayState { Hidden, Opening, Open, Closing }

        private OverlayState state = OverlayState.Hidden;
        private bool scatterStarted;
        private bool pendingDismiss;
        private bool shuttingDown;

        private AppSettings settings;
        private readonly KeyboardHook keyboardHook;
        private readonly HotCornerManager hotCorners;
        private readonly TrayIcon tray;
        private readonly WindowEnumerator enumerator = new WindowEnumerator();
        private readonly DesktopCaptureManager desktop = new DesktopCaptureManager();
        private readonly PerformanceBoost boost = new PerformanceBoost();
        private readonly WallpaperManager wallpaper;
        private readonly WindowAnimationManager animation;
        private readonly OverlayChromeWindow chrome = new OverlayChromeWindow();
        private readonly WindowWatcher watcher;
        private readonly WallpaperKeeper wallpaperKeeper = new WallpaperKeeper();
        private readonly BackdropWindow backdrop = new BackdropWindow();
        private readonly EdgeStripWindow edge = new EdgeStripWindow();
        private byte edgeRestTarget = 255;
        private readonly UpdateChecker updates;
        private bool blurActive; // blur-behind on, over the live desktop backdrop
        private byte desktopRestTarget; // desktop layer opacity once the scatter has finished
        private bool decorationsHidden;
        private WindowThumb? selectOnLand;
        private ThumbnailManager thumbs = null!;
        private IntPtr hwnd;

        private MonitorHelper.MonitorBounds monitor = MonitorHelper.GetPrimaryMonitor();
        private double dpiScale = 1.0;
        private double refreshPeriodMs = 1000.0 / 60;
        private WindowThumb? selected;
        private string filter = string.Empty;
        private IntPtr previousForeground;
        private IntPtr startedFrom; // the active window when the overview opened
        private string? appFilter; // current-app mode: only this process's windows

        // Desktop background opacity, animated between 255 and the dim level.
        private volatile byte desktopOpacity = 255;

        private FileSystemWatcher? settingsWatcher;
        private DispatcherTimer? settingsReloadTimer;

        public MainWindow()
        {
            InitializeComponent();

            settings = AppSettings.Load(writeBack: true);
            settings.ApplyRunOnStartup();

            wallpaper = new WallpaperManager(BackgroundImage);
            animation = new WindowAnimationManager(Dispatcher);
            watcher = new WindowWatcher(Dispatcher);
            watcher.Changed += SyncWindows;
            watcher.ForegroundChanged += OnForegroundChanged;

            keyboardHook = new KeyboardHook(HotkeyParser.Parse(settings.Hotkey));
            keyboardHook.HotkeyPressed += app => Dispatcher.BeginInvoke(new Action(() => Toggle(app)));
            keyboardHook.OverlayKey += (vk, shift) => Dispatcher.BeginInvoke(new Action(() => HandleOverlayKey(vk, shift)));
            if (!keyboardHook.IsInstalled)
                Log.Info("Keyboard hook unavailable; hotkey disabled, overlay keys handled by WPF");

            // The hot corner toggles: hitting it again while the overview is up goes
            // back to the window you started from.
            hotCorners = new HotCornerManager(() => settings, () =>
            {
                if (state == OverlayState.Hidden)
                {
                    Open();
                }
                else if (state == OverlayState.Open || state == OverlayState.Opening)
                {
                    if (startedFrom != IntPtr.Zero && IsWindow(startedFrom))
                        previousForeground = startedFrom;
                    Dismiss(null);
                }
            });

            tray = new TrayIcon(
                onScatter: () => Dispatcher.BeginInvoke(new Action(() => Toggle())),
                onSettings: () => Dispatcher.BeginInvoke(new Action(ShowSettings)),
                updateSettings: UpdateSettings,
                onExit: () => Application.Current.Shutdown());

            updates = new UpdateChecker(() => settings.CheckForUpdates, (version, url) => tray.ShowUpdate(version, url));
            updates.Start();

            ScatterCanvas.MouseDown += ScatterCanvas_MouseDown;
            KeyDown += MainWindow_KeyDown;
            // Clicking the overlay raises it over the taskbar again (and away from the backdrop).
            Activated += (_, _) =>
            {
                if (state == OverlayState.Hidden) return;
                backdrop.KeepUnder(hwnd);
                edge.KeepUnder(hwnd);
                RaiseTaskbars();
            };

            SystemEvents.DisplaySettingsChanged += OnDisplayOrSessionChanged;
            SystemEvents.SessionSwitch += OnDisplayOrSessionChanged;
            SystemEvents.PowerModeChanged += OnDisplayOrSessionChanged;

            ApplySettings();
            WatchSettingsFile();
        }

        /// <summary>
        /// Creates the window handle without showing anything. The old version
        /// showed the overlay at startup and hid it on Loaded, which flashed a
        /// black full-screen window every time the app launched.
        /// </summary>
        public void Initialize()
        {
            Left = -32000;
            Top = -32000;
            Width = 100;
            Height = 100;
            hwnd = new WindowInteropHelper(this).EnsureHandle();

            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);

            thumbs = new ThumbnailManager(hwnd, ScatterCanvas, chrome.Surface);
            thumbs.ThumbClicked += OnThumbClicked;
            thumbs.ThumbHovered += OnThumbHovered;
            thumbs.CloseClicked += CloseWindow;

            backdrop.Initialize();
            edge.Initialize();
            int corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttributeInt(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            new WindowInteropHelper(chrome).EnsureHandle();
            chrome.AttachTo(hwnd);
            wallpaperKeeper.RecoverFromPreviousRun();

            Log.Info($"Started. Hotkey {keyboardHook.Hotkey}, settings at {AppSettings.SettingsPath}");
        }

        #region Settings

        private void ApplySettings()
        {
            keyboardHook.Hotkey = HotkeyParser.Parse(settings.Hotkey);
            keyboardHook.AppHotkey = HotkeyParser.TryParse(settings.AppWindowsHotkey, out var appKey) ? appKey : null;
            hotCorners.Refresh();
            if (thumbs != null && state != OverlayState.Hidden)
                thumbs.SetHighlightColor(settings.ResolveHighlightColor(), settings.HighlightGlow);
            tray.Update(settings, keyboardHook.Hotkey.ToString());
        }

        private void UpdateSettings(Action<AppSettings> change)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool wasStartup = settings.RunOnStartup;
                change(settings);
                settings.Normalize();
                settings.Save();
                if (settings.RunOnStartup != wasStartup)
                    settings.ApplyRunOnStartup();
                ApplySettings();
            }));
        }

        private SettingsWindow? settingsWindow;

        public void ShowSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsWindow(settings, UpdateSettings);
                settingsWindow.Closed += (_, _) =>
                {
                    settingsWindow = null;
                    WindowEnumerator.ShownOwnWindow = IntPtr.Zero;
                };
                settingsWindow.Show();
                WindowEnumerator.ShownOwnWindow = new WindowInteropHelper(settingsWindow).Handle;
            }
            if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
            settingsWindow.Activate();
            // From the tray or --settings the app isn't in front, so a plain Activate is refused.
            ForceForegroundWindow(new WindowInteropHelper(settingsWindow).Handle);
        }

        /// <summary>Edits to settings.json take effect immediately, no restart needed.</summary>
        private void WatchSettingsFile()
        {
            try
            {
                settingsReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                settingsReloadTimer.Tick += (_, _) =>
                {
                    settingsReloadTimer.Stop();
                    var loaded = AppSettings.TryLoadExisting(out string? error);
                    if (loaded == null)
                    {
                        if (error != null)
                            tray.ShowBalloon("settings.json has an error", $"Keeping the previous settings ({error}).");
                        return;
                    }
                    bool startupChanged = loaded.RunOnStartup != settings.RunOnStartup;
                    settings = loaded;
                    if (startupChanged) settings.ApplyRunOnStartup();
                    ApplySettings();
                };

                settingsWatcher = new FileSystemWatcher(Path.GetDirectoryName(AppSettings.SettingsPath)!, Path.GetFileName(AppSettings.SettingsPath))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                FileSystemEventHandler onChange = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    settingsReloadTimer.Stop();
                    settingsReloadTimer.Start();
                }));
                settingsWatcher.Changed += onChange;
                settingsWatcher.Created += onChange;
                settingsWatcher.Renamed += (s, e) => onChange(s, e);
                settingsWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Log.Error("Watching settings file", ex);
            }
        }

        #endregion

        #region Open / close

        /// <summary>The window the overview opened from, if it's shown and the setting is on.</summary>
        private WindowInfo? CenterTarget(List<WindowInfo> windows) =>
            settings.CenterActiveWindow ? windows.Find(w => w.Handle == startedFrom) : null;

        /// <summary>Hotkey, tray click and --toggle: open when hidden, otherwise dismiss.</summary>
        public void Toggle(bool currentAppOnly = false)
        {
            if (state == OverlayState.Hidden) Open(currentAppOnly);
            else Dismiss(null);
        }

        /// <summary>
        /// The process whose windows the current-app mode shows: the active window's.
        /// Null (show everything) when the desktop or a window we don't list is active.
        /// </summary>
        private static string? ActiveAppProcess(List<WindowInfo> windows)
        {
            IntPtr fg = GetForegroundWindow();
            var active = windows.Find(w => w.Handle == fg);
            return active?.ProcessName is { Length: > 0 } name ? name : null;
        }

        private async void Open(bool currentAppOnly = false)
        {
            if (state != OverlayState.Hidden || shuttingDown) return;
            state = OverlayState.Opening;
            scatterStarted = false;
            pendingDismiss = false;

            try
            {
                GetCursorPos(out POINT cursor);
                monitor = MonitorHelper.GetMonitorFromPoint(cursor.X, cursor.Y);
                dpiScale = MonitorHelper.GetDpiScaleForMonitor(monitor);
                if (dpiScale <= 0) dpiScale = 1.0;

                var windows = enumerator.EnumerateVisibleWindows(monitor);
                var allWindows = windows; // top of the Z-order first
                appFilter = currentAppOnly ? ActiveAppProcess(windows) : null;
                if (appFilter != null)
                    windows = windows.FindAll(w => w.ProcessName == appFilter);
                if (windows.Count == 0)
                {
                    state = OverlayState.Hidden;
                    ShowToast("No windows to show");
                    return;
                }

                previousForeground = startedFrom = GetForegroundWindow();
                watcher.Start();
                var layouts = WindowLayoutCalculator.Calculate(windows, monitor.WorkArea, dpiScale, settings.ShowWindowTitles, CenterTarget(windows));

                boost.Enter();

                // Size the overlay (DIPs for WPF, physical for Win32) and show it
                // off-screen first, so nothing is visible until every thumbnail is
                // registered and composed.
                int heightPx = monitor.Height - 1; // a not-quite-fullscreen window keeps Windows' fullscreen heuristics out of the way
                Width = monitor.Width / dpiScale;
                Height = heightPx / dpiScale;
                Left = -32000;
                Top = -32000;
                if (!IsVisible) Show();
                SetWindowPos(hwnd, HWND_TOPMOST, -32000, -32000, monitor.Width, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);

                // Background. The overlay's own sharp desktop layer starts fully opaque
                // (looking exactly like the real desktop) and fades during the scatter:
                // down to the dim level over black, or all the way out to reveal the
                // blurred (and dimmed) desktop underneath.
                BackgroundImage.Effect = null;
                SetBlur(false);
                // Before the desktop layer: with rounded thumbnails it must be a composition visual too.
                thumbs.SetRoundedCorners(settings.RoundedCorners, settings.CornerRadius);
                if (desktop.Capture(hwnd, monitor, compositor: thumbs.Compositor))
                {
                    // The desktop came out a plain DWM thumbnail after all: it would cover
                    // rounded thumbnails, so this time they're plain (square) ones too.
                    if (thumbs.Compositor != null && !desktop.IsComposed)
                        thumbs.SetRoundedCorners(false, settings.CornerRadius);
                    wallpaper.Clear();
                    if (settings.BlurBackground && backdrop.Prepare(monitor, heightPx, dpiScale))
                    {
                        SetBlur(true);
                        (DimOverlay.Opacity, desktopRestTarget) = BlurMix(settings.BlurStrength, settings.BackgroundDim);
                    }
                    else
                    {
                        DimOverlay.Opacity = 0;
                        desktopRestTarget = DimTargetOpacity();
                    }
                }
                else
                {
                    wallpaper.Apply(monitor.Width / dpiScale, heightPx / dpiScale, monitor.Width);
                    if (settings.BlurBackground)
                        BackgroundImage.Effect = new System.Windows.Media.Effects.BlurEffect
                        {
                            Radius = 40 * settings.BlurStrength,
                            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
                        };
                    DimOverlay.Opacity = settings.BackgroundDim;
                    desktopRestTarget = 0;
                    // Let WPF render the wallpaper before the window comes on screen.
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                    if (state != OverlayState.Opening) return; // hidden meanwhile (display change, lock)
                }
                desktopOpacity = 255;

                thumbs.SetHighlightColor(settings.ResolveHighlightColor(), settings.HighlightGlow);
                // Enumeration is top-first; DWM stacks in registration order. In
                // current-app mode the other windows are registered too, in their place
                // in the stack, and then sent backstage: they shrink into the middle of
                // the screen and fade out while the app's windows scatter.
                var leaving = new HashSet<WindowInfo>(allWindows.Except(windows));
                var byWindow = layouts.ToDictionary(l => l.Window);
                var stack = allWindows.Select(w => byWindow.TryGetValue(w, out var l) ? l : LeavingLayout(w)).ToList();
                thumbs.Register(Enumerable.Reverse(stack), dpiScale, settings.ShowWindowTitles);
                foreach (var t in thumbs.Thumbs.Where(t => leaving.Contains(t.Window)).ToList())
                    thumbs.SendBackstage(t);
                if (thumbs.Thumbs.Count == 0)
                {
                    HideOverlay();
                    ShowToast("No windows to show");
                    return;
                }

                DwmFlush();

                SetWindowPos(hwnd, HWND_TOPMOST, monitor.Left, monitor.Top, monitor.Width, heightPx, SWP_SHOWWINDOW);
                // Moving across monitors with different DPI makes WPF apply Windows'
                // suggested (scaled) size; re-assert the exact rect.
                SetWindowPos(hwnd, HWND_TOPMOST, monitor.Left, monitor.Top, monitor.Width, heightPx, SWP_NOACTIVATE);
                ForceForegroundWindow(hwnd);
                Activate();
                Focus();
                backdrop.MoveUnder(hwnd, monitor, heightPx);
                if (desktop.IsActive)
                {
                    // Windows' blur-behind comes out ~12% darker than the sharp desktop
                    // (measured: 0.877 at 0% dim, 0.882 at 35%), so match that on the edge row.
                    edgeRestTarget = blurActive
                        ? (byte)Math.Round(DimTargetOpacity() * (1 - (1 - BlurBrightness) * settings.BlurStrength))
                        : DimTargetOpacity();
                    edge.ShowUnder(hwnd, monitor, monitor.Height - heightPx, dpiScale, 255);
                }
                RaiseTaskbars();

                keyboardHook.CaptureOverlayKeys = true;

                // The overlay now covers the screen: let a live wallpaper keep playing.
                if (settings.KeepWallpaperAnimating)
                    wallpaperKeeper.Release(thumbs.Thumbs.Select(t => t.WindowHandle));

                SelectClosestTo(cursor.X - monitor.Left, cursor.Y - monitor.Top, useSlots: true);

                byte dimTarget = desktopRestTarget;
                var snapshot = thumbs.Snapshot();
                var pulseTarget = snapshot.Length > 0 ? snapshot[^1] : null;
                var backstage = thumbs.Backstage.ToHashSet();
                scatterStarted = true;
                refreshPeriodMs = MonitorHelper.GetRefreshPeriodMs(monitor);
                animation.Animate(snapshot.Concat(backstage).ToArray(), t => t.Slot, settings.AnimationSpeed, refreshPeriodMs,
                    e => SetDesktopOpacity(Lerp(255, dimTarget, e)),
                    OnScatterComplete, "scatter",
                    warmUp: toggle => Pulse(toggle, pulseTarget),
                    fade: t => backstage.Contains(t) ? ThumbFade.Out : ThumbFade.None);

                if (pendingDismiss)
                    Dismiss(null);
            }
            catch (Exception ex)
            {
                Log.Error("Opening overlay", ex);
                HideOverlay();
            }
        }

        private void OnScatterComplete()
        {
            if (state != OverlayState.Opening) return;
            state = OverlayState.Open;
            foreach (var t in thumbs.Backstage) t.Opacity = 0; // faded out; stays so until the return

            thumbs.SetInteractive(true);

            // The title/selection layer and app icons are only needed once the
            // thumbnails have landed. Doing this work during the animation (a
            // full-screen layered window render plus cross-process icon queries)
            // competed with DWM for the opening frames.
            chrome.ShowOver(monitor.Left, monitor.Top, monitor.Width, monitor.Height - 1, dpiScale);
            RaiseTaskbars();
            thumbs.LoadIcons();
            chrome.FadeIn(0.12);
            decorationsHidden = false;

            EnterIdle();

            // The mouse may have moved during the animation.
            if (IsMouseOver && Mouse.DirectlyOver is Border { Tag: WindowThumb hovered })
                OnThumbHovered(hovered);

            // Windows opened or closed during the scatter animation.
            SyncWindows();
        }

        /// <summary>
        /// Keep DWM composing while idle: one tiny invisible change per frame on a
        /// single surface (the old loop re-sent every thumbnail every frame).
        /// </summary>
        private void EnterIdle()
        {
            if (state != OverlayState.Open || animation.IsAnimating) return;
            var first = thumbs.Thumbs.Count > 0 ? thumbs.Thumbs[0] : null; // never touch the live list off-thread
            animation.StartKeepAlive(toggle => Pulse(toggle, first));
        }

        /// <summary>
        /// Brings the overview up to date with windows opened or closed while it is
        /// open. New windows get a free spot of their own (nearest where they opened)
        /// and fly into it; nothing else moves. Only when there's no room left is the
        /// whole overview laid out again.
        /// </summary>
        private void SyncWindows()
        {
            if (state != OverlayState.Open || shuttingDown) return;
            try
            {
                bool removed = false;
                foreach (var t in thumbs.Thumbs.ToArray())
                {
                    IntPtr h = t.WindowHandle;
                    // Minimized counts as gone (its thumbnail would be blank); restored, it comes back as a new one.
                    if (IsWindow(h) && IsWindowVisible(h) && !IsCloaked(h) && !IsIconic(h)) continue;
                    RemoveThumb(t);
                    removed = true;
                }
                if (thumbs.Thumbs.Count == 0)
                {
                    Dismiss(null);
                    return;
                }

                int room = WindowEnumerator.MaxWindows - thumbs.Thumbs.Count;
                var fresh = room <= 0 ? new List<WindowInfo>() : enumerator.EnumerateVisibleWindows(monitor)
                    .Where(w => !thumbs.Contains(w.Handle))
                    .Where(w => appFilter == null || w.ProcessName == appFilter)
                    .Take(room)
                    .ToList(); // top of the Z-order first
                if (fresh.Count == 0)
                {
                    if (removed) FillFreedSpace();
                    return;
                }

                // Same scale as the thumbnails already shown.
                var existing = thumbs.Thumbs.ToList();
                var scales = existing.Where(t => t.Original.W > 0).Select(t => t.Slot.W / t.Original.W).OrderBy(x => x).ToList();
                double scale = scales.Count > 0 ? scales[scales.Count / 2] : 0.3;

                // Make room near where each new window opened, nudging the others aside.
                var rects = existing.Select(t => t.Slot).ToList();
                bool reflow = false;
                foreach (var win in fresh)
                {
                    var placed = WindowLayoutCalculator.Insert(rects, win, scale, monitor.WorkArea, dpiScale, settings.ShowWindowTitles);
                    if (placed == null) { reflow = true; break; }
                    rects = placed.ToList(); // existing first, then the new ones in order
                }

                var newLayouts = new List<WindowLayout>();
                bool anyMoved = false;
                if (!reflow)
                {
                    for (int i = 0; i < fresh.Count; i++)
                    {
                        var r = rects[existing.Count + i];
                        newLayouts.Add(new WindowLayout { Window = fresh[i], X = r.X, Y = r.Y, Width = r.W, Height = r.H });
                    }
                    for (int i = 0; i < existing.Count; i++)
                    {
                        var t = existing[i];
                        var r = rects[i];
                        bool moved = Math.Abs(r.X - t.Slot.X) > 0.5 || Math.Abs(r.Y - t.Slot.Y) > 0.5 || Math.Abs(r.W - t.Slot.W) > 0.5;
                        t.Slot = r;
                        if (!moved) continue;
                        anyMoved = true;
                        // Its title, ring and hit target follow once it has moved.
                        thumbs.HideLabel(t);
                        t.ClickTarget.IsHitTestVisible = false;
                        if (ReferenceEquals(t, selected)) thumbs.SetSelected(null);
                    }
                }
                else
                {
                    // No room even after shrinking: lay everything out again.
                    var all = fresh.Concat(existing.Select(t => t.Window).Reverse()).ToList();
                    var layouts = WindowLayoutCalculator.Calculate(all, monitor.WorkArea, dpiScale, settings.ShowWindowTitles, CenterTarget(all));
                    var byWindow = layouts.ToDictionary(l => l.Window);
                    foreach (var t in existing)
                        if (byWindow.TryGetValue(t.Window, out var l))
                            t.Slot = new ThumbRect(l.X, l.Y, l.Width, l.Height);
                    newLayouts = fresh.Where(byWindow.ContainsKey).Select(w => byWindow[w]).ToList();

                    thumbs.SetInteractive(false);
                    chrome.HideDecorations();
                    decorationsHidden = true;
                }

                // New thumbnails appear in their spot and pop in (DWM stacks by
                // registration order: add the bottom-most first).
                var added = new HashSet<WindowThumb>();
                foreach (var layout in Enumerable.Reverse(newLayouts))
                {
                    var slot = new ThumbRect(layout.X, layout.Y, layout.Width, layout.Height);
                    var t = thumbs.Add(layout, slot.Scaled(0.75), startOpacity: 0);
                    if (t == null) continue;
                    thumbs.HideLabel(t);
                    added.Add(t);
                }
                if (added.Count == 0 && !reflow && !anyMoved)
                {
                    thumbs.SetInteractive(true);
                    thumbs.SetSelected(selected);
                    if (removed) RestartIdle();
                    return;
                }
                Log.Info($"Added {added.Count} window(s) opened while the overlay was up{(reflow ? " (re-laid out)" : "")}");
                if (settings.KeepWallpaperAnimating)
                    wallpaperKeeper.Release(added.Select(t => t.WindowHandle));

                if (filter.Length > 0) SetFilter(filter);

                // Windows usually activates a newly opened window. Take the focus back
                // (keys and Alt+F4 belong to the overlay), but remember it as the window
                // to return to, and select it so Enter goes straight there.
                IntPtr fg = GetForegroundWindow();
                var opened = added.FirstOrDefault(t => t.WindowHandle == fg);
                if (opened != null)
                {
                    previousForeground = fg;
                    selectOnLand = opened; // once it has landed: the ring would wait at the empty spot
                }
                if (fg != hwnd)
                {
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    ForceForegroundWindow(hwnd);
                    backdrop.KeepUnder(hwnd);
                    edge.KeepUnder(hwnd);
                    RaiseTaskbars();
                }

                animation.Animate(thumbs.Snapshot(), t => t.Slot, Math.Max(0.28, settings.AnimationSpeed), refreshPeriodMs,
                    null, OnSyncAnimationComplete, "add", pop: added.Contains);
            }
            catch (Exception ex)
            {
                Log.Error("Updating windows while open", ex);
            }
        }

        private void OnSyncAnimationComplete()
        {
            if (state != OverlayState.Open) return;
            thumbs.SetInteractive(true);
            thumbs.SetSelected(selected);
            thumbs.LoadIcons();
            if (decorationsHidden)
            {
                chrome.FadeIn(0.12);
                if (filter.Length > 0) SetFilter(filter);
                decorationsHidden = false;
            }
            EnterIdle();
            if (IsMouseOver && Mouse.DirectlyOver is Border { Tag: WindowThumb hovered })
                OnThumbHovered(hovered);
            if (selectOnLand != null && selectOnLand.MatchesFilter && thumbs.Thumbs.Contains(selectOnLand))
                Select(selectOnLand);
            selectOnLand = null;
        }

        /// <summary>
        /// The user switched to a window some other way while the overview is up (a
        /// taskbar button, Alt+Tab): go there, as if its thumbnail had been clicked,
        /// instead of leaving it hidden behind the overlay. Newly opened windows are
        /// handled by <see cref="SyncWindows"/>; the Start menu, taskbar and other shell
        /// surfaces are ignored.
        /// </summary>
        private void OnForegroundChanged(IntPtr h)
        {
            if (state != OverlayState.Open || h == hwnd || watcher.WasJustShown(h)) return;
            if (watcher.WindowJustMinimized)
            {
                // Windows handed the focus on after a window minimized itself; the
                // user didn't pick this window, so keep the overview (and the keys).
                ForceForegroundWindow(hwnd);
                return;
            }

            var thumb = thumbs.Thumbs.FirstOrDefault(t => t.WindowHandle == h);
            if (thumb != null)
            {
                Dismiss(thumb);
            }
            else if (WindowEnumerator.IsSwitchable(h))
            {
                previousForeground = h;
                Dismiss(null);
            }
        }

        /// <summary>
        /// Puts the taskbar(s) back above the overlay, which is topmost and would
        /// otherwise cover them: a docked taskbar stays visible and usable, and an
        /// auto-hiding one can still slide in from the edge.
        /// </summary>
        private static void RaiseTaskbars()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                    SetWindowPos(tray, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                IntPtr h = IntPtr.Zero;
                while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                    SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch (Exception ex)
            {
                Log.Error("Raising taskbar", ex);
            }
        }

        /// <summary>
        /// Windows closed and nothing new opened: the rest move and grow into the
        /// space they left, keeping their arrangement.
        /// </summary>
        private void FillFreedSpace()
        {
            var current = thumbs.Thumbs.ToList();
            var rects = WindowLayoutCalculator.Regrow(current.Select(t => (t.Window, t.Slot)).ToList(),
                monitor.WorkArea, dpiScale, settings.ShowWindowTitles);
            bool anyMoved = false;
            if (rects != null)
            {
                for (int i = 0; i < current.Count; i++)
                {
                    var t = current[i];
                    var r = rects[i];
                    bool moved = Math.Abs(r.X - t.Slot.X) > 0.5 || Math.Abs(r.Y - t.Slot.Y) > 0.5 || Math.Abs(r.W - t.Slot.W) > 0.5;
                    t.Slot = r;
                    if (!moved) continue;
                    anyMoved = true;
                    // Its title, ring and hit target follow once it has moved.
                    thumbs.HideLabel(t);
                    t.ClickTarget.IsHitTestVisible = false;
                    if (ReferenceEquals(t, selected)) thumbs.SetSelected(null);
                }
            }
            if (!anyMoved)
            {
                RestartIdle();
                return;
            }
            animation.Animate(thumbs.Snapshot(), t => t.Slot, Math.Max(0.28, settings.AnimationSpeed), refreshPeriodMs,
                null, OnSyncAnimationComplete, "fill");
        }

        /// <summary>
        /// Where a window that isn't part of a current-app overview goes: a small copy
        /// of it in the middle of the screen, which it shrinks into while fading out.
        /// </summary>
        private WindowLayout LeavingLayout(WindowInfo w)
        {
            var area = monitor.WorkArea;
            double s = 0.08;
            double width = Math.Max(1, w.Width * s), height = Math.Max(1, w.Height * s);
            return new WindowLayout
            {
                Window = w,
                X = area.X + area.W / 2 - width / 2,
                Y = area.Y + area.H / 2 - height / 2,
                Width = width,
                Height = height,
            };
        }

        /// <summary>The keep-alive pulses one thumbnail; make sure it's still a live one.</summary>
        private void RestartIdle()
        {
            if (animation.IsAnimating) return;
            animation.StopKeepAlive();
            EnterIdle();
        }

        private void RemoveThumb(WindowThumb thumb)
        {
            bool wasSelected = ReferenceEquals(selected, thumb);
            var center = thumb.Slot;
            thumbs.Remove(thumb);
            if (wasSelected) selected = null;
            if (thumbs.Thumbs.Count == 0) return;
            if (filter.Length > 0) SetFilter(filter);
            if (wasSelected) SelectClosestTo(center.CenterX, center.CenterY, useSlots: true);
        }

        /// <summary>
        /// Animates everything back to the real windows (from wherever the
        /// thumbnails currently are, so it can interrupt the opening animation),
        /// then activates <paramref name="target"/> or the previously active window.
        /// </summary>
        private void Dismiss(WindowThumb? target)
        {
            if (state == OverlayState.Hidden || state == OverlayState.Closing) return;
            if (state == OverlayState.Opening && !scatterStarted)
            {
                pendingDismiss = true;
                return;
            }

            state = OverlayState.Closing;
            animation.Stop();
            chrome.HideDecorations();
            thumbs.SetInteractive(false);

            if (target != null)
            {
                thumbs.BringToFront(target);
                // Never return a window dimmed by the filter.
                target.Opacity = 255;
            }
            foreach (var t in thumbs.Thumbs) t.Opacity = 255;

            // Current-app mode: the other windows come back out of the middle.
            foreach (var t in thumbs.Backstage.ToList())
            {
                if (IsWindow(t.WindowHandle) && IsWindowVisible(t.WindowHandle) && !IsCloaked(t.WindowHandle) && !IsIconic(t.WindowHandle))
                    t.Opacity = 255;
                else
                    thumbs.DropBackstage(t);
            }
            var returning = thumbs.Backstage.ToHashSet();

            byte from = desktopOpacity;
            animation.Animate(thumbs.Snapshot().Concat(returning).ToArray(), t => t.Original, settings.ReturnDuration, refreshPeriodMs,
                e => SetDesktopOpacity(Lerp(from, 255, e)),
                () => FinishDismiss(target), "return",
                fade: t => returning.Contains(t) ? ThumbFade.In : ThumbFade.None);
        }

        private void FinishDismiss(WindowThumb? target)
        {
            try
            {
                if (target != null && IsWindow(target.WindowHandle))
                {
                    if (IsIconic(target.WindowHandle))
                        ShowWindow(target.WindowHandle, SW_RESTORE);
                    // Do this while the overlay still owns the foreground, otherwise
                    // Windows' foreground lock can refuse it.
                    ForceForegroundWindow(target.WindowHandle);
                }
                else if (previousForeground != IntPtr.Zero && IsWindow(previousForeground))
                {
                    ForceForegroundWindow(previousForeground);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Activating window", ex);
            }
            HideOverlay();
        }

        /// <summary>Hides immediately and releases every resource held while open.</summary>
        private void HideOverlay()
        {
            keyboardHook.CaptureOverlayKeys = false;
            watcher.Stop();
            animation.Stop();

            // Backdrop first: it is topmost, and hidden after the overlay it would
            // flash the wallpaper over every window.
            backdrop.HideBackdrop();
            edge.HideStrip();
            Hide();
            chrome.HideChrome();

            thumbs?.Clear();
            wallpaperKeeper.Restore();
            desktop.Cleanup();
            wallpaper.Clear();

            selected = null;
            selectOnLand = null;
            decorationsHidden = false;
            filter = string.Empty;
            previousForeground = startedFrom = IntPtr.Zero;
            appFilter = null;
            boost.Exit();
            state = OverlayState.Hidden;
        }

        /// <summary>
        /// One invisible change (opacity off by one on alternate frames) that forces
        /// DWM to compose a frame. Thread-safe; used by the pre-roll and keep-alive.
        /// </summary>
        private void Pulse(bool toggle, WindowThumb? fallback)
        {
            if (desktop.IsActive)
            {
                // Off by one either way; at 0 (blur fully revealed) go up instead of down.
                byte o = desktopOpacity;
                desktop.SetOpacity(!toggle ? o : o > 0 ? (byte)(o - 1) : (byte)1);
            }
            else if (fallback != null)
            {
                byte o = fallback.Opacity;
                ThumbnailManager.PushToDwm(fallback, toggle && o > 0 ? (byte)(o - 1) : o);
            }
        }

        private const double BlurBrightness = 0.88;

        /// <summary>
        /// Blur strength below full: the sharp desktop layer (a DWM thumbnail, drawn
        /// above the overlay's dim layer, so it can't be dimmed by it) rests partly
        /// opaque over the blur. Returns the dim layer's opacity and the sharp layer's
        /// so the result is <paramref name="strength"/> blur, 1 - strength sharp, both
        /// darkened by exactly <paramref name="dim"/>.
        /// </summary>
        internal static (double dimOpacity, byte sharpOpacity) BlurMix(double strength, double dim)
        {
            double sharp = (1 - strength) * (1 - dim);      // weight of the sharp desktop
            double blurred = strength * (1 - dim);          // weight of the blur
            double rest = 1 - sharp;                        // what the sharp layer leaves visible
            double dimLayerBrightness = rest <= 0 ? 1 : Math.Clamp(blurred / rest, 0, 1);
            return (1 - dimLayerBrightness, (byte)Math.Round(255 * sharp));
        }

        private byte DimTargetOpacity() => (byte)Math.Round(255 * (1 - settings.BackgroundDim));

        /// <summary>
        /// Blur-behind on the overlay: its transparent background shows a blurred
        /// copy of what's directly under it (the backdrop's live desktop). Needs a
        /// transparent WPF background and the DWM frame extended over the whole
        /// client area so DWM uses its per-pixel alpha.
        /// </summary>
        private void SetBlur(bool on)
        {
            if (on == blurActive) return;
            blurActive = on;
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget != null)
                source.CompositionTarget.BackgroundColor = on ? Colors.Transparent : Colors.Black;
            Background = on ? Brushes.Transparent : Brushes.Black;
            var margins = on ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new MARGINS();
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            SetAccent(hwnd, on ? ACCENT_ENABLE_BLURBEHIND : ACCENT_DISABLED);
        }

        private void SetDesktopOpacity(byte value)
        {
            desktopOpacity = value;
            desktop.SetOpacity(value);
            // The edge row has no blur layer under it, so it fades from the sharp
            // desktop to the dimmed one in step with the overlay's own fade.
            double progress = desktopRestTarget >= 255 ? 1 : (255.0 - value) / (255 - desktopRestTarget);
            edge.SetOpacity(Lerp(255, edgeRestTarget, Math.Clamp(progress, 0, 1)));
        }

        private static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);

        private void OnDisplayOrSessionChanged(object? sender, EventArgs e)
        {
            // Monitor layout/DPI changed, session locked or system suspending:
            // the overlay's geometry is stale, so just get out of the way.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (state != OverlayState.Hidden) HideOverlay();
            }));
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Alt+F4 on the overlay used to close it for good (and with it the app).
            if (!shuttingDown)
            {
                e.Cancel = true;
                Dismiss(null);
                return;
            }
            base.OnClosing(e);
        }

        /// <summary>Called by the App on exit.</summary>
        public void Shutdown()
        {
            if (shuttingDown) return;
            shuttingDown = true;

            SystemEvents.DisplaySettingsChanged -= OnDisplayOrSessionChanged;
            SystemEvents.SessionSwitch -= OnDisplayOrSessionChanged;
            SystemEvents.PowerModeChanged -= OnDisplayOrSessionChanged;

            if (state != OverlayState.Hidden) HideOverlay();
            wallpaperKeeper.Restore();
            wallpaperKeeper.Flush(1500);
            settingsWatcher?.Dispose();
            hotCorners.Stop();
            updates.Stop();
            keyboardHook.Dispose();
            tray.Dispose();
            boost.Exit();
            settingsWindow?.Close();
            chrome.Close();
            backdrop.Close();
            edge.Close();
            Close();
        }

        #endregion

        #region Input

        private void HandleOverlayKey(int vk, bool shift)
        {
            if (state != OverlayState.Open && state != OverlayState.Opening) return;

            switch (vk)
            {
                case VK_ESCAPE:
                    if (filter.Length > 0) SetFilter(string.Empty);
                    else Dismiss(null);
                    return;
                case VK_RETURN:
                    if (selected != null && selected.MatchesFilter) Dismiss(selected);
                    else if (filter.Length == 0) Dismiss(null);
                    return;
                case VK_TAB: SelectNext(shift ? -1 : 1); return;
                case VK_LEFT: SelectInDirection(-1, 0); return;
                case VK_RIGHT: SelectInDirection(1, 0); return;
                case VK_UP: SelectInDirection(0, -1); return;
                case VK_DOWN: SelectInDirection(0, 1); return;
                case VK_HOME: Select(Candidates().FirstOrDefault()); return;
                case VK_END: Select(Candidates().LastOrDefault()); return;
                case VK_DELETE: if (selected != null) CloseWindow(selected); return;
                case VK_BACK:
                    if (filter.Length > 0) SetFilter(filter.Substring(0, filter.Length - 1));
                    return;
            }

            char? c = KeyboardHook.ToFilterChar(vk);
            if (c != null && !(c == ' ' && filter.Length == 0))
                SetFilter(filter + c);
        }

        /// <summary>Only used if the global hook could not be installed.</summary>
        private void MainWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (keyboardHook.IsInstalled) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            int vk = KeyInterop.VirtualKeyFromKey(key);
            HandleOverlayKey(vk, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            e.Handled = true;
        }

        private void OnThumbClicked(WindowThumb thumb, MouseButton button)
        {
            if (state != OverlayState.Open) return;
            if (button == MouseButton.Left) Dismiss(thumb);
            else if (button == MouseButton.Middle) CloseWindow(thumb);
        }

        private void OnThumbHovered(WindowThumb thumb)
        {
            if (state == OverlayState.Open && thumb.MatchesFilter) Select(thumb);
        }

        private void ScatterCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Clicking the empty background dismisses, like Mission Control.
            if (ReferenceEquals(e.OriginalSource, ScatterCanvas) && state == OverlayState.Open)
            {
                e.Handled = true;
                Dismiss(null);
            }
        }

        /// <summary>
        /// Middle-click / Delete: asks the window to close. If it's still there
        /// shortly after (an unsaved-changes prompt), switch to it so the prompt
        /// isn't stuck behind the overlay; otherwise drop its thumbnail.
        /// </summary>
        private async void CloseWindow(WindowThumb thumb)
        {
            if (state != OverlayState.Open) return;
            IntPtr h = thumb.WindowHandle;
            PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(60);
                if (state != OverlayState.Open || !thumbs.Thumbs.Contains(thumb)) return;
                if (!IsWindow(h) || !IsWindowVisible(h) || IsCloaked(h)) break;
            }
            if (state != OverlayState.Open || !thumbs.Thumbs.Contains(thumb)) return;

            if (IsWindow(h) && IsWindowVisible(h) && !IsCloaked(h))
            {
                Dismiss(thumb);
                return;
            }

            RemoveThumb(thumb);
            if (thumbs.Thumbs.Count == 0)
                Dismiss(null);
            else
                FillFreedSpace();
        }

        #endregion

        #region Selection & filter

        private IEnumerable<WindowThumb> Candidates() => thumbs.Thumbs.Where(t => t.MatchesFilter);

        private void Select(WindowThumb? thumb)
        {
            selected = thumb;
            thumbs.SetSelected(thumb);
        }

        private void SetFilter(string text)
        {
            filter = text;
            int matches = thumbs.ApplyFilter(filter);
            chrome.SetFilter(filter, matches, thumbs.Thumbs.Count);
            if (selected == null || !selected.MatchesFilter)
                Select(Candidates().OrderBy(t => t.Slot.Y).ThenBy(t => t.Slot.X).FirstOrDefault());
        }

        private void SelectClosestTo(double x, double y, bool useSlots)
        {
            Select(Candidates()
                .OrderBy(t =>
                {
                    var r = useSlots ? t.Slot : t.Current;
                    double dx = r.CenterX - x, dy = r.CenterY - y;
                    return dx * dx + dy * dy;
                })
                .FirstOrDefault());
        }

        /// <summary>Tab order: reading order (top-to-bottom, left-to-right) of the slots.</summary>
        private void SelectNext(int direction)
        {
            var list = Candidates()
                .OrderBy(t => Math.Round(t.Slot.CenterY / Math.Max(1, monitor.Height / 6.0)))
                .ThenBy(t => t.Slot.X)
                .ToList();
            if (list.Count == 0) return;
            int i = selected != null ? list.IndexOf(selected) : -1;
            i = i < 0 ? (direction > 0 ? 0 : list.Count - 1) : (i + direction + list.Count) % list.Count;
            Select(list[i]);
        }

        /// <summary>
        /// Picks the nearest thumbnail in a direction, preferring ones that are
        /// well aligned with that direction (within a 45° cone first).
        /// </summary>
        private void SelectInDirection(int dx, int dy)
        {
            var list = Candidates().ToList();
            if (list.Count == 0) return;
            if (selected == null || !list.Contains(selected))
            {
                Select(list[0]);
                return;
            }

            double cx = selected.Slot.CenterX, cy = selected.Slot.CenterY;
            WindowThumb? best = null;
            double bestScore = double.MaxValue;
            foreach (var t in list)
            {
                if (ReferenceEquals(t, selected)) continue;
                double ox = t.Slot.CenterX - cx, oy = t.Slot.CenterY - cy;
                double along = ox * dx + oy * dy;    // distance in the wanted direction
                double across = Math.Abs(ox * dy) + Math.Abs(oy * dx);
                if (along <= 0) continue;
                // Off-axis candidates cost more; outside the 45° cone even more.
                double score = along + across * (across > along ? 4 : 1.5);
                if (score < bestScore) { bestScore = score; best = t; }
            }
            if (best != null) Select(best);
        }

        #endregion

        private void ShowToast(string message)
        {
            try
            {
                var m = MonitorHelper.GetMonitorFromCursor();
                double scale = MonitorHelper.GetDpiScaleForMonitor(m);
                const double w = 280, h = 64;

                var toast = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ShowActivated = false,
                    AllowsTransparency = true,
                    Opacity = 0,
                    Background = Brushes.Transparent,
                    Width = w,
                    Height = h,
                    Left = (m.Left + m.Width / 2.0) / scale - w / 2,
                    Top = (m.Top + m.Height / 2.0) / scale - h / 2,
                    Content = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(230, 30, 30, 30)),
                        CornerRadius = new CornerRadius(10),
                        Child = new TextBlock
                        {
                            Text = message,
                            Foreground = Brushes.White,
                            FontSize = 14,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                };
                toast.Show();
                toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(280))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                    };
                    fadeOut.Completed += (_, _) => toast.Close();
                    toast.BeginAnimation(OpacityProperty, fadeOut);
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Toast", ex);
            }
        }
    }
}
