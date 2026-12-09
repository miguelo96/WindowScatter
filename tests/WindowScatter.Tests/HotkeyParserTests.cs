namespace WindowScatter.Tests;

public class HotkeyParserTests
{
    [Theory]
    [InlineData("Win+W", HotkeyModifiers.Win, 'W')]
    [InlineData("ctrl+alt+space", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 0x20)]
    [InlineData(" Shift + Tab ", HotkeyModifiers.Shift, 0x09)]
    [InlineData("F13", HotkeyModifiers.None, 0x7C)]
    [InlineData("Ctrl++", HotkeyModifiers.Ctrl, 0xBB)]
    [InlineData("Windows+5", HotkeyModifiers.Win, '5')]
    public void Parses_valid_hotkeys(string text, HotkeyModifiers modifiers, int vk)
    {
        Assert.True(HotkeyParser.TryParse(text, out var hotkey));
        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(vk, hotkey.VirtualKeyCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Win")]          // no key
    [InlineData("Win+Foo")]      // unknown key
    [InlineData("A+B")]          // two keys
    [InlineData("Win++W")]       // empty part
    public void Rejects_invalid_hotkeys(string? text)
    {
        Assert.False(HotkeyParser.TryParse(text, out _));
    }

    [Fact]
    public void Parse_falls_back_to_Win_W()
    {
        var hotkey = HotkeyParser.Parse("nonsense");
        Assert.Equal(HotkeyModifiers.Win, hotkey.Modifiers);
        Assert.Equal('W', hotkey.VirtualKeyCode);
    }

    [Theory]
    [InlineData("Win+W")]
    [InlineData("Win+Ctrl+Alt+Shift+F5")]
    [InlineData("Ctrl+Space")]
    public void ToString_round_trips(string text)
    {
        Assert.True(HotkeyParser.TryParse(text, out var hotkey));
        Assert.True(HotkeyParser.TryParse(hotkey.ToString(), out var again));
        Assert.Equal(hotkey.Modifiers, again.Modifiers);
        Assert.Equal(hotkey.VirtualKeyCode, again.VirtualKeyCode);
    }
}
