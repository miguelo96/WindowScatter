# WindowScatter

A Windows utility that brings macOS Exposé-style window management to your desktop. Trigger it with a hotkey or hot corner and all your open windows fan out into a live thumbnail overview. Click one to switch to it, press Escape to dismiss.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![Framework](https://img.shields.io/badge/.NET-10.0-purple)
![WPF](https://img.shields.io/badge/UI-WPF-blueviolet)

---

## Features

- **Live DWM thumbnails**: windows are rendered in real time by the Desktop Window Manager, not static screenshots
- **Seamless scatter animation**: thumbnails start exactly on top of the real windows, fan out while the desktop dims, and land back on them when you leave; the animation can be interrupted and reversed at any point
- **Organic layout that fills the screen**: thumbnails keep each window's shape and roughly where it is on screen, in a loose staggered arrangement rather than a grid. Sizes are evened out (a maximized window isn't shown much bigger than a small one), and everything grows together until the thumbnails nearly touch, so a few windows get big thumbnails
- **Live updates while open**: a window that opens while the overview is up pops in near where it opened, with the thumbnails around it nudged aside to make room (everything is re-laid out only when there's no room left); windows that close disappear from the overview, and the rest keep their arrangement but grow into the space they leave, the ones next to the gap spreading into it
- **Taskbar stays usable**: the taskbar sits above the overview (an auto-hiding one still slides in); switching to a window from the taskbar or with Alt+Tab closes the overview and goes there
- **Live wallpapers keep playing**: Wallpaper Engine and Lively pause while a window is maximized; the overview keeps them animating behind the thumbnails
- **Dim or blur**: the desktop behind the thumbnails is either darkened or blurred, with adjustable strength (live, so animated wallpapers keep moving under the blur)
- **Titles and icons** under every thumbnail, plus a selection ring for keyboard use
- **Rounded corners** on the thumbnails, with an adjustable radius (can be turned off)
- **Type to filter**: start typing to narrow down by window title or process name
- **Keyboard navigation**: arrows, Tab, Home/End and Enter
- **Close windows from the overview**: click the red × on the hovered thumbnail's corner, middle-click it, or press Delete. If the app asks to save first, WindowScatter switches to it so the prompt isn't hidden
- **Hot corners**: per-monitor, with a configurable delay; won't fire while dragging or while a fullscreen app (game, video) is in front, and won't re-open when you dismiss with the mouse still in the corner. Flick into the corner again while the overview is up to go back to the window you started from
- **Configurable hotkey** (default `Win+W`); press it again to close the overview
- **Your window in the middle**: the window you were using is placed at the center of the overview, so you don't have to look for it
- **Current app only**: `Win+Shift+W` shows just the windows of the app you're in, like all your browser windows; the other windows shrink into the middle of the screen and fade out (and come back the same way)
- **Live settings**: edits to `settings.json` apply immediately, no restart
- **Multi-monitor aware**: the overview opens on the monitor your cursor is on, at that monitor's DPI
- **Custom highlight**: the selection ring can be any color (blue by default, white or your Windows accent color in the tray menu), with an optional glow
- **Tray icon**: click to open the overview; menu for settings, hot corner, background, highlight color, titles, run-on-startup, settings file and log
- **Update notifications**: the tray tells you when a new release is out (once a day check, can be turned off)
- **Settings window**: every option in one place (tray menu > Settings...), with Apply to try changes without closing it; `settings.json` still works too
- **Command line**: `--toggle`, `--settings` and `--quit`, for mouse buttons, Stream Deck, AutoHotkey, etc.

---

## Requirements

- Windows 10 or Windows 11
- Nothing else for the regular release zip (it's self-contained)
- The small `-framework-dependent` zip needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (Windows offers to download it the first time if it's missing)
- To build from source: the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) or newer

---

## Getting Started

### Install

With [winget](https://learn.microsoft.com/windows/package-manager/winget/) (once the package is approved in the winget repository):

```powershell
winget install miguelo96.WindowScatter
```

Or download a zip from [Releases](https://github.com/miguelo96/WindowScatter/releases), unzip it anywhere and run `WindowScatter.exe`:

| Zip | Size | Needs |
|---|---|---|
| `WindowScatter-vX.zip` | ~60 MB | Nothing |
| `WindowScatter-vX-framework-dependent.zip` | ~0.1 MB | .NET 10 Desktop Runtime |

### Build from source

```bash
git clone https://github.com/miguelo96/WindowScatter.git
cd WindowScatter
dotnet build -c Release
dotnet run --project src/WindowScatter
dotnet test tests/WindowScatter.Tests
```

Or open `WindowScatter.slnx` in Visual Studio 2026 and hit Run.

To make the release zips and the winget manifests: `./scripts/publish.ps1` (version from the csproj, or `-Version 4.0.0`). The zips land in `artifacts/`, the manifests in `packaging/winget/`.

### Run

The app runs in the background with a tray icon. Once running:

1. Press **Win+W** (default), click the tray icon, or park the mouse in the top-left corner
2. Click a thumbnail (or use the keyboard) to switch to that window
3. Press **Escape**, the hotkey again, or click the empty background to dismiss

Only one copy runs at a time; launching the exe again opens the overview in the running copy.

### Command line

| Argument | Effect |
|---|---|
| *(none)* | Start, or open/close the overview if already running |
| `--toggle` | Open/close the overview |
| `--settings` | Open the settings window |
| `--quit` | Exit the running instance |

---

## Configuration

Settings are stored in `settings.json` next to the executable (or in `%APPDATA%\WindowScatter` if that folder isn't writable). The file is created on first run, and changes are picked up immediately. If the file contains an error, the previous settings stay in effect and the file is left as is.

```json
{
  "Hotkey": "Win+W",
  "AppWindowsHotkey": "Win+Shift+W",
  "EnableHotCorners": true,
  "HotCornerPosition": "TopLeft",
  "HotCornerDelay": 500,
  "DisableHotCornerInFullscreen": true,
  "AnimationSpeed": 0.25,
  "ReturnAnimationSpeed": null,
  "HighlightColor": "#0A84FF",
  "HighlightGlow": false,
  "RoundedCorners": true,
  "CornerRadius": 16,
  "BackgroundDim": 0.3,
  "ShowWindowTitles": true,
  "CenterActiveWindow": true,
  "BackgroundStyle": "Dim",
  "BlurStrength": 1.0,
  "KeepWallpaperAnimating": true,
  "CheckForUpdates": true,
  "RunOnStartup": false
}
```

| Setting | Type | Default | Description |
|---|---|---|---|
| `Hotkey` | string | `"Win+W"` | Keyboard shortcut to open/close the overview. Modifiers: `Win`, `Ctrl`, `Alt`, `Shift` |
| `AppWindowsHotkey` | string | `"Win+Shift+W"` | Shows only the windows of the app you're in (all your Firefox windows, say). `""` turns it off |
| `EnableHotCorners` | bool | `true` | Whether moving the cursor to a screen corner opens the overview |
| `HotCornerPosition` | string | `"TopLeft"` | `TopLeft`, `TopRight`, `BottomLeft` or `BottomRight` |
| `HotCornerDelay` | int | `500` | Milliseconds the cursor must stay in the corner |
| `DisableHotCornerInFullscreen` | bool | `true` | Ignore the hot corner while a fullscreen app is in front |
| `AnimationSpeed` | double | `0.25` | Duration of the scatter animation in seconds (0 to 3) |
| `ReturnAnimationSpeed` | double or null | `null` | Duration of the return animation in seconds (0 to 3); `null` uses `AnimationSpeed` |
| `HighlightColor` | string | `"#0A84FF"` | Color of the selection ring and its glow: a color name (`"DodgerBlue"`), `"#RRGGBB"`, or `"Accent"` for your Windows accent color |
| `HighlightGlow` | bool | `false` | A soft glow of the highlight color around the selection ring |
| `RoundedCorners` | bool | `true` | Rounded thumbnail corners, like Windows 11's windows. Relies on an undocumented Windows function; where it isn't available the thumbnails stay square |
| `CornerRadius` | double | `16` | Radius of the rounded corners in pixels at 100% scaling (1 to 24); 8 matches Windows 11's windows. The selection ring follows it |
| `BackgroundDim` | double | `0.3` | How much the desktop is darkened behind the thumbnails (0 to 1) |
| `ShowWindowTitles` | bool | `true` | Show the title and icon under each thumbnail |
| `CenterActiveWindow` | bool | `true` | Put the window you were using in the middle of the overview |
| `BackgroundStyle` | string | `"Dim"` | `"Dim"` darkens the desktop behind the thumbnails; `"Blur"` blurs the live desktop (still dimmed by `BackgroundDim`, set it to 0 for blur only). Also in the tray menu |
| `BlurStrength` | double | `1.0` | How blurred the `"Blur"` background is (0 to 1). 1 is Windows' full blur; lower values mix the sharp desktop back in (Windows' blur has a fixed radius, so it can't go stronger) |
| `KeepWallpaperAnimating` | bool | `true` | With Wallpaper Engine or Lively running, keep the wallpaper animating behind the overview even if a maximized window would normally pause it (the windows' maximized flag is cleared while the overview is open and put back when it closes; their size and position don't change) |
| `CheckForUpdates` | bool | `true` | Once a day, ask GitHub whether there's a newer release; if so, the tray menu gets a download link. Only GitHub's public releases API is contacted |
| `RunOnStartup` | bool | `false` | Launch at logon (HKCU Run key); also in the tray menu |

Errors are logged to `%LOCALAPPDATA%\WindowScatter\log.txt` (tray menu > Open log).

### Hotkey format

Modifiers and key separated by `+`. Examples:

```
Win+W
Ctrl+Alt+Space
Win+Shift+E
F13
```

Letters, digits, `F1`-`F24`, `Space`, `Tab`, arrows, `Home`/`End`/`PageUp`/`PageDown`, `Insert`/`Delete`, `Num0`-`Num9` and punctuation (`` ` `` `-` `=` `[` `]` `;` `'` `,` `.` `/`) are supported. An invalid hotkey falls back to `Win+W` (and is logged).

---

## Controls (while the overview is open)

| Input | Action |
|---|---|
| Click a thumbnail | Switch to that window |
| × on a thumbnail / middle-click / `Delete` | Close that window |
| Click the background | Dismiss |
| Type letters/digits | Filter by title or process name |
| `Backspace` | Edit the filter |
| `Tab` / `Shift+Tab` | Next / previous window (reading order) |
| Arrow keys | Nearest window in that direction |
| `Home` / `End` | First / last window |
| `Enter` | Switch to the selected window |
| `Escape` | Clear the filter, or dismiss |
| Hotkey again | Dismiss |

---

## Project Structure

```
WindowScatter/
├── src/WindowScatter/
│   ├── App.xaml / .cs                    # Single instance, command line, crash logging
│   ├── WindowScatter.csproj, app.manifest
│   ├── Assets/WindowScatter.ico          # The exe's icon (generated by scripts/make-icon.cs)
│   ├── Overlay/
│   │   ├── MainWindow.xaml / .cs         # The overlay: open/close state machine, input, selection, filter
│   │   ├── OverlayChromeWindow.cs        # Click-through window above the overlay for titles, selection, filter box
│   │   ├── BackdropWindow.cs             # Live desktop under the overlay, for the blurred background
│   │   ├── EdgeStripWindow.cs            # Fills the screen's last pixel row, which the overlay leaves free
│   │   ├── DesktopCaptureManager.cs      # Live desktop background (DWM thumbnail of the shell desktop)
│   │   ├── WallpaperManager.cs           # Wallpaper fallback background
│   │   └── WallpaperKeeper.cs            # Keeps live wallpapers animating under the overview
│   ├── Thumbnails/
│   │   ├── ThumbnailManager.cs           # Thumbnail registration + their WPF hit targets and labels
│   │   ├── ThumbnailCompositor.cs        # Rounded thumbnails (DirectComposition visuals)
│   │   └── WindowAnimationManager.cs     # Vsync-paced animation thread (DwmFlush, refresh-counted clock) and idle keep-alive
│   ├── Layout/
│   │   └── WindowLayoutCalculator.cs     # Overview layout
│   ├── WindowTracking/
│   │   ├── WindowEnumerator.cs           # Alt+Tab-style list of windows on a monitor
│   │   ├── WindowWatcher.cs              # WinEvent hooks: windows opened/closed/minimized while the overlay is up
│   │   └── WindowInfo.cs                 # Data types
│   ├── Input/
│   │   ├── KeyboardHook.cs               # Global hotkey + overlay keys (low-level hook on its own thread)
│   │   ├── HotkeyParser.cs               # "Win+W" -> modifiers + virtual key
│   │   └── HotCornerManager.cs           # Hot corner polling
│   ├── Settings/
│   │   ├── AppSettings.cs                # settings.json load/save/validation
│   │   └── SettingsWindow.xaml / .cs     # Settings window (tray menu > Settings..., or --settings)
│   ├── Shell/
│   │   ├── TrayIcon.cs                   # Notification-area icon and menu
│   │   ├── AppIcon.cs                    # The icon, drawn in code (tray, windows, and the exe's .ico)
│   │   └── UpdateChecker.cs              # Daily check of GitHub's latest release
│   └── Platform/
│       ├── Win32Interop.cs               # P/Invoke declarations
│       ├── MonitorHelper.cs              # Monitor bounds and DPI
│       ├── PerformanceBoost.cs           # Priority / timer / working-set tweaks while open
│       └── Log.cs                        # %LOCALAPPDATA%\WindowScatter\log.txt
├── tests/WindowScatter.Tests/            # xUnit tests: layout, settings, hotkeys
├── scripts/
│   ├── make-icon.cs                      # Regenerates the exe's icon: dotnet run --file scripts/make-icon.cs
│   ├── publish.ps1                       # Builds both release zips and the winget manifests
│   ├── winget-manifests.ps1              # Writes the winget manifests for a version
│   └── monitor-lag.ps1                   # Animation timing probe (WINDOWSCATTER_FRAMELOG)
├── packaging/winget/                     # winget manifests, in the winget-pkgs folder layout
├── WindowScatter.slnx
└── .github/workflows/ci.yml              # Build, test and publish on every push
```


---

## How It Works

1. A low-level keyboard hook (on its own thread) catches the hotkey system-wide
2. `WindowEnumerator` lists the Alt+Tab-eligible windows on the monitor under the cursor
3. `WindowLayoutCalculator` scatters slots across the screen (balanced by quadrant), gives each window the slot nearest its real position, then evens out the sizes and grows all thumbnails together, pushing overlapping ones apart, until they fill the screen
4. The overlay is prepared off-screen: a DWM thumbnail of the desktop as the background, then one thumbnail per window placed exactly over the real window
5. The overlay moves on-screen and `WindowAnimationManager` animates the thumbnails to their slots while the desktop dims; titles and the selection ring are drawn by `OverlayChromeWindow`, which sits above the DWM thumbnails
6. On selection, everything animates back, the chosen window is activated, and the overlay hides, revealing the real windows exactly where the thumbnails were

---

## Known Limitations

- Windows only; relies heavily on DWM and Win32 APIs
- Minimized windows are not shown (DWM has nothing to draw for them)
- One monitor at a time: the overview shows the windows of the monitor under the cursor
- The exe isn't code-signed, so SmartScreen may ask for confirmation the first time you run it

---

## License

MIT
