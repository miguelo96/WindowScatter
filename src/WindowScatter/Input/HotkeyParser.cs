using System;
using System.Collections.Generic;

namespace WindowScatter
{
    [Flags]
    public enum HotkeyModifiers
    {
        None = 0,
        Ctrl = 0x01,
        Alt = 0x02,
        Shift = 0x04,
        Win = 0x08,
    }

    public sealed class HotkeyParser
    {
        public HotkeyModifiers Modifiers { get; private set; }
        public int VirtualKeyCode { get; private set; }

        private static readonly Dictionary<string, int> NamedKeys = BuildNamedKeys();

        public static HotkeyParser Parse(string hotkey)
        {
            if (TryParse(hotkey, out var result))
                return result;
            TryParse("Win+W", out result);
            return result;
        }

        /// <summary>
        /// Parses strings like "Win+W", "Ctrl+Alt+Space", "F13". Exactly one
        /// non-modifier key is required; unknown key names fail instead of
        /// silently producing a hotkey that can never fire.
        /// </summary>
        public static bool TryParse(string? hotkey, out HotkeyParser result)
        {
            result = new HotkeyParser();
            if (string.IsNullOrWhiteSpace(hotkey))
                return false;

            // "Ctrl++" style: treat a trailing '+' as the plus key.
            string text = hotkey.Trim();
            var parts = new List<string>(text.Split('+', StringSplitOptions.TrimEntries));
            if (text.EndsWith("++")) { parts.RemoveAll(string.IsNullOrEmpty); parts.Add("plus"); }

            int keyCount = 0;
            foreach (var raw in parts)
            {
                if (raw.Length == 0) return false;
                string key = raw.ToLowerInvariant();

                switch (key)
                {
                    case "ctrl": case "control": result.Modifiers |= HotkeyModifiers.Ctrl; continue;
                    case "alt": result.Modifiers |= HotkeyModifiers.Alt; continue;
                    case "shift": result.Modifiers |= HotkeyModifiers.Shift; continue;
                    case "win": case "windows": case "super": case "meta": result.Modifiers |= HotkeyModifiers.Win; continue;
                }

                int vk = GetVirtualKeyCode(key);
                if (vk == 0) return false;
                result.VirtualKeyCode = vk;
                keyCount++;
            }

            return keyCount == 1;
        }

        private static int GetVirtualKeyCode(string keyName)
        {
            if (keyName.Length == 1)
            {
                char c = keyName[0];
                if (c >= 'a' && c <= 'z') return char.ToUpperInvariant(c);
                if (c >= '0' && c <= '9') return c;
            }
            return NamedKeys.TryGetValue(keyName, out int vk) ? vk : 0;
        }

        private static Dictionary<string, int> BuildNamedKeys()
        {
            var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["tab"] = 0x09, ["enter"] = 0x0D, ["return"] = 0x0D, ["space"] = 0x20,
                ["esc"] = 0x1B, ["escape"] = 0x1B, ["backspace"] = 0x08,
                ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
                ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21,
                ["pagedown"] = 0x22, ["pgdn"] = 0x22,
                ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
                ["capslock"] = 0x14, ["pause"] = 0x13, ["scrolllock"] = 0x91, ["printscreen"] = 0x2C,
                ["apps"] = 0x5D, ["menu"] = 0x5D,
                ["`"] = 0xC0, ["backtick"] = 0xC0, ["tilde"] = 0xC0, ["-"] = 0xBD, ["minus"] = 0xBD,
                ["="] = 0xBB, ["plus"] = 0xBB, ["equals"] = 0xBB, ["["] = 0xDB, ["]"] = 0xDD,
                ["\\"] = 0xDC, [";"] = 0xBA, ["'"] = 0xDE, [","] = 0xBC, ["comma"] = 0xBC,
                ["."] = 0xBE, ["period"] = 0xBE, ["/"] = 0xBF, ["slash"] = 0xBF,
            };
            for (int i = 1; i <= 24; i++) keys["f" + i] = 0x70 + i - 1;
            for (int i = 0; i <= 9; i++) keys["num" + i] = 0x60 + i;
            return keys;
        }

        public override string ToString()
        {
            var parts = new List<string>();
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
            if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
            parts.Add(KeyName(VirtualKeyCode));
            return string.Join("+", parts);
        }

        private static string KeyName(int vk)
        {
            if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            foreach (var kv in NamedKeys)
                if (kv.Value == vk && kv.Key.Length > 1) return char.ToUpperInvariant(kv.Key[0]) + kv.Key.Substring(1);
            return $"0x{vk:X2}";
        }
    }
}
