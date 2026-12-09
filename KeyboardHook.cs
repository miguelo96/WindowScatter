using System;
using System.Runtime.InteropServices;
using System.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Global low-level keyboard hook running on its own thread with its own
    /// message loop.
    ///
    /// Why a dedicated thread: Windows silently removes a low-level hook whose
    /// callback doesn't return within LowLevelHooksTimeout. When the hook lived on
    /// the UI thread, any UI stall (layout, thumbnail setup, GC) delayed every
    /// keystroke system-wide and could get the hook dropped, after which the
    /// hotkey stopped working until restart.
    ///
    /// Modifier state is read with GetAsyncKeyState instead of being tracked from
    /// key events: LL hooks report VK_LCONTROL/VK_RCONTROL etc., never the generic
    /// VK_CONTROL the old tracker compared against (so Ctrl/Alt/Shift hotkeys never
    /// matched), and tracking got stuck whenever a key-up was missed (Win+L, UAC).
    /// </summary>
    internal sealed class KeyboardHook : IDisposable
    {
        // Marks keys we inject ourselves so the hook ignores them.
        private static readonly UIntPtr InjectedMarker = (UIntPtr)0x57534354; // "WSCT"
        // Unassigned virtual key; tapping it while Win is held stops the Start
        // menu from opening on Win release (same trick AutoHotkey uses).
        private const byte MaskKey = 0xE8;

        private readonly Thread thread;
        private readonly ManualResetEventSlim started = new ManualResetEventSlim(false);
        private LowLevelKeyboardProc? proc; // keep the delegate alive
        private IntPtr hookId;
        private uint threadId;
        private int heldVk; // hotkey key we swallowed the key-down of, until its key-up

        private volatile HotkeyParser hotkey;
        private volatile HotkeyParser? appHotkey;

        /// <summary>While true, navigation/typing keys are swallowed and routed to <see cref="OverlayKey"/>.</summary>
        public volatile bool CaptureOverlayKeys;

        /// <summary>Raised on the hook thread (true for the current-app hotkey). Handlers must not block.</summary>
        public event Action<bool>? HotkeyPressed;

        /// <summary>Raised on the hook thread with (virtual key, shift held).</summary>
        public event Action<int, bool>? OverlayKey;

        public bool IsInstalled => hookId != IntPtr.Zero;

        public KeyboardHook(HotkeyParser hotkey)
        {
            this.hotkey = hotkey;
            thread = new Thread(ThreadMain) { IsBackground = true, Name = "WindowScatterKeyboardHook" };
            thread.Start();
            started.Wait(2000);
        }

        public HotkeyParser Hotkey
        {
            get => hotkey;
            set => hotkey = value;
        }

        /// <summary>Shows only the current app's windows; null = off.</summary>
        public HotkeyParser? AppHotkey
        {
            get => appHotkey;
            set => appHotkey = value;
        }

        private void ThreadMain()
        {
            threadId = GetCurrentThreadId();
            proc = HookCallback;
            hookId = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            if (hookId == IntPtr.Zero)
                Log.Info($"SetWindowsHookEx failed: {Marshal.GetLastWin32Error()}");
            started.Set();

            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0) { }

            if (hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hookId);
                hookId = IntPtr.Zero;
            }
        }

        private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private static HotkeyModifiers CurrentModifiers()
        {
            var m = HotkeyModifiers.None;
            if (IsDown(VK_CONTROL)) m |= HotkeyModifiers.Ctrl;
            if (IsDown(VK_MENU)) m |= HotkeyModifiers.Alt;
            if (IsDown(VK_SHIFT)) m |= HotkeyModifiers.Shift;
            if (IsDown(VK_LWIN) || IsDown(VK_RWIN)) m |= HotkeyModifiers.Win;
            return m;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
                return CallNextHookEx(hookId, nCode, wParam, lParam);

            try
            {
                var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (kb.dwExtraInfo == InjectedMarker)
                    return CallNextHookEx(hookId, nCode, wParam, lParam);

                int msg = (int)wParam;
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                int vk = (int)kb.vkCode;

                if (vk == heldVk)
                {
                    // Swallow auto-repeat so holding the hotkey doesn't toggle repeatedly,
                    // and the key-up of a key-down we swallowed.
                    if (up) heldVk = 0;
                    if (up || down) return (IntPtr)1;
                }
                else if (down && (Matches(hotkey, vk, out bool app) || Matches(appHotkey, vk, out app)))
                {
                    heldVk = vk;
                    if (CurrentModifiers().HasFlag(HotkeyModifiers.Win))
                    {
                        keybd_event(MaskKey, 0, 0, InjectedMarker);
                        keybd_event(MaskKey, 0, KEYEVENTF_KEYUP, InjectedMarker);
                    }
                    HotkeyPressed?.Invoke(app);
                    return (IntPtr)1;
                }

                if (CaptureOverlayKeys && IsOverlayKey(vk) && OverlayHasFocus())
                {
                    var mods = CurrentModifiers();
                    // Leave system shortcuts (Alt+Tab, Win+D, Ctrl+Shift+Esc...) alone.
                    if ((mods & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0)
                    {
                        if (down)
                            OverlayKey?.Invoke(vk, mods.HasFlag(HotkeyModifiers.Shift));
                        return (IntPtr)1;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Keyboard hook", ex);
            }

            return CallNextHookEx(hookId, nCode, wParam, lParam);
        }

        private bool Matches(HotkeyParser? hk, int vk, out bool isAppHotkey)
        {
            isAppHotkey = hk != null && ReferenceEquals(hk, appHotkey);
            return hk != null && hk.VirtualKeyCode == vk && CurrentModifiers() == hk.Modifiers;
        }

        private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

        /// <summary>
        /// Typing goes to the overlay only while it (or the taskbar above it) is in
        /// front: with the Start menu or search open over it, keys must reach them.
        /// </summary>
        private static bool OverlayHasFocus()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == OwnProcessId) return true;
            string cls = GetWindowClass(fg);
            return cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
        }

        private static bool IsOverlayKey(int vk)
        {
            if (vk >= 'A' && vk <= 'Z') return true;
            if (vk >= '0' && vk <= '9') return true;
            if (vk >= 0x60 && vk <= 0x69) return true; // numpad digits
            switch (vk)
            {
                case VK_ESCAPE: case VK_RETURN: case VK_TAB: case VK_BACK: case VK_SPACE:
                case VK_LEFT: case VK_RIGHT: case VK_UP: case VK_DOWN:
                case VK_HOME: case VK_END: case VK_DELETE:
                case 0xBD: case 0xBE: case 0xBC: // - . ,
                    return true;
            }
            return false;
        }

        /// <summary>Maps an overlay key to the character it types in the filter box, if any.</summary>
        public static char? ToFilterChar(int vk)
        {
            if (vk >= 'A' && vk <= 'Z') return char.ToLowerInvariant((char)vk);
            if (vk >= '0' && vk <= '9') return (char)vk;
            if (vk >= 0x60 && vk <= 0x69) return (char)('0' + vk - 0x60);
            return vk switch
            {
                VK_SPACE => ' ',
                0xBD => '-',
                0xBE => '.',
                0xBC => ',',
                _ => null
            };
        }

        public void Dispose()
        {
            if (threadId != 0)
                PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }
    }
}
