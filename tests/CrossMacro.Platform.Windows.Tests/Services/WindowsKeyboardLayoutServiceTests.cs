using CrossMacro.Infrastructure.Services.Hotkeys;
using CrossMacro.Platform.Abstractions.Input.Keyboard;
using CrossMacro.Platform.Windows.Helpers;

namespace CrossMacro.Platform.Windows.Tests.Services;

public sealed class WindowsKeyboardLayoutServiceTests
{
    private readonly WindowsKeyboardLayoutService _service = new();

    [Fact]
    public void GetKeyName_WhenUnknownEvdevCode_ReturnsFallbackKeyLabel()
    {
        var name = _service.GetKeyName(9999);

        Assert.Equal("Key_9999", name);
    }

    [Theory]
    [InlineData(InputEventCode.KEY_PAUSE, "Pause")]
    [InlineData(InputEventCode.KEY_KPENTER, "NumpadEnter")]
    [InlineData(InputEventCode.KEY_KPPLUS, "NumpadPlus")]
    [InlineData(InputEventCode.KEY_MENU, "Menu")]
    [InlineData(InputEventCode.KEY_F21, "F21")]
    [InlineData(InputEventCode.KEY_F24, "F24")]
    [InlineData(InputEventCode.KEY_PLAYPAUSE, "PlayPause")]
    [InlineData(InputEventCode.KEY_VOLUMEUP, "VolumeUp")]
    [InlineData(InputEventCode.KEY_SYSRQ, "PrintScreen")]
    [InlineData(InputEventCode.KEY_NUMLOCK, "NumLock")]
    [InlineData(InputEventCode.KEY_SCROLLLOCK, "ScrollLock")]
    [InlineData(InputEventCode.KEY_LEFTSHIFT, "LeftShift")]
    [InlineData(InputEventCode.KEY_LEFTCTRL, "LeftCtrl")]
    [InlineData(InputEventCode.KEY_LEFTALT, "LeftAlt")]
    [InlineData(InputEventCode.KEY_LEFTMETA, "LeftWin")]
    [InlineData(InputEventCode.KEY_RIGHTSHIFT, "RightShift")]
    [InlineData(InputEventCode.KEY_RIGHTCTRL, "RightCtrl")]
    [InlineData(InputEventCode.KEY_RIGHTALT, "RightAlt")]
    [InlineData(InputEventCode.KEY_RIGHTMETA, "RightWin")]
    public void GetKeyName_ForNonPrintableKeys_ReturnsExpectedName(int keyCode, string expected)
    {
        Assert.Equal(expected, _service.GetKeyName(keyCode));
        Assert.Equal(keyCode, _service.GetKeyCode(expected));
    }

    public static TheoryData<int> ShortcutKeys()
    {
        var keys = new TheoryData<int> { InputEventCode.KEY_KPENTER };
        for (ushort vk = 1; vk <= byte.MaxValue; vk++)
        {
            var code = WindowsKeyMap.GetEvdevCode(vk);
            if (code is not 0 && !InputEventCode.IsModifierKey(code))
            {
                keys.Add(code);
            }
        }

        return keys;
    }

    [Theory]
    [MemberData(nameof(ShortcutKeys))]
    public void CapturedShortcut_PreservesPhysicalKeyAndModifiers(int keyCode)
    {
        // Even when the layout supplies no printable name, the key must remain usable.
        var mapper = new KeyCodeMapper(new WindowsKeyboardLayoutService(_ => null, _ => -1));
        var builder = new HotkeyStringBuilder(mapper);
        var normalizer = new ShortcutHotkeyNormalizer(mapper, builder);
        var captured = builder.Build(keyCode, new HashSet<int> { InputEventCode.KEY_LEFTCTRL });

        Assert.True(normalizer.TryNormalize(captured, out var normalized, out var error), error);
        Assert.Equal(captured, normalized);
        var mapping = new HotkeyParser(mapper).Parse(normalized!);
        Assert.Equal(keyCode, mapping.MainKey);
        Assert.Equal(InputEventCode.KEY_LEFTCTRL, Assert.Single(mapping.RequiredModifiers));
        Assert.True(new HotkeyMatcher().TryMatch(keyCode, new HashSet<int> { InputEventCode.KEY_RIGHTCTRL }, mapping, "play"));
    }

    [Theory]
    [InlineData(InputEventCode.KEY_ENTER, "ENTRAR", "Enter")]
    [InlineData(InputEventCode.KEY_KP0, "NUMERO 0", "Numpad0")]
    [InlineData(InputEventCode.KEY_KP9, "NÚMERO 9", "Numpad9")]
    [InlineData(InputEventCode.KEY_KPPLUS, "Num +", "NumpadPlus")]
    [InlineData(InputEventCode.KEY_KPPLUS, "Numpad+", "NumpadPlus")]
    [InlineData(InputEventCode.KEY_ENTER, "Eingabe", "Enter")]
    [InlineData(InputEventCode.KEY_SPACE, "Boşluk", "Space")]
    [InlineData(InputEventCode.KEY_DELETE, "Suppr", "Delete")]
    [InlineData(InputEventCode.KEY_PAGEUP, "Página arriba", "PageUp")]
    [InlineData(InputEventCode.KEY_LEFT, "Влево", "Left")]
    [InlineData(InputEventCode.KEY_RIGHT, "右", "Right")]
    public void LegacyShortcut_UsesWindowsLabelOnlyForReading(int keyCode, string label, string expected)
    {
        var layout = new WindowsKeyboardLayoutService(code => code == keyCode ? label : null, _ => -1);
        Assert.Equal(expected, layout.GetKeyName(keyCode));
        var mapper = new KeyCodeMapper(layout);
        var normalizer = new ShortcutHotkeyNormalizer(mapper, new HotkeyStringBuilder(mapper));

        Assert.True(normalizer.TryNormalize("Shift+" + label, out var normalized, out var error), error);
        Assert.Equal("Shift+" + expected, normalized);
        Assert.Equal(keyCode, new HotkeyParser(mapper).Parse("Shift+" + label).MainKey);
        Assert.Equal(keyCode, new HotkeyParser(mapper).Parse(normalized!).MainKey);
    }

    [Fact]
    public void LegacySharedEnterLabel_PrefersMainEnterWithoutMergingNewCaptures()
    {
        var layout = new WindowsKeyboardLayoutService(
            code => code is InputEventCode.KEY_ENTER or InputEventCode.KEY_KPENTER ? "ENTRAR" : null, _ => -1);

        Assert.Equal(InputEventCode.KEY_ENTER, layout.GetKeyCode("ENTRAR"));
        Assert.Equal("Enter", layout.GetKeyName(InputEventCode.KEY_ENTER));
        Assert.Equal("NumpadEnter", layout.GetKeyName(InputEventCode.KEY_KPENTER));
    }

    [Theory]
    [InlineData("Ö", "Ctrl+Ö")]
    [InlineData("Ж", "Ctrl+Ж")]
    [InlineData("+", "Ctrl+Plus")]
    public void PrintableShortcut_KeepsLayoutCharacterWithoutBreakingChord(string label, string expected)
    {
        const int key = InputEventCode.KEY_SEMICOLON;
        var layout = new WindowsKeyboardLayoutService(code => code == key ? label : null, c => c == label[0] ? key : -1);
        var mapper = new KeyCodeMapper(layout);
        var builder = new HotkeyStringBuilder(mapper);
        var captured = builder.Build(key, new HashSet<int> { InputEventCode.KEY_LEFTCTRL });

        Assert.Equal(expected, captured);
        Assert.Equal(key, new HotkeyParser(mapper).Parse(captured).MainKey);
    }

    [Fact]
    public void DuplicatePrintableLabel_DoesNotBindTheOtherKey()
    {
        var layout = new WindowsKeyboardLayoutService(_ => "\\", _ => InputEventCode.KEY_BACKSLASH);
        var mapper = new KeyCodeMapper(layout);
        var captured = new HotkeyStringBuilder(mapper).Build(InputEventCode.KEY_102ND, new HashSet<int>());

        Assert.Equal(InputEventCode.KEY_102ND, new HotkeyParser(mapper).Parse(captured).MainKey);
    }

    [Fact]
    public void GetKeyCode_WhenUnknownOrAmbiguous_ReturnsMinusOne()
    {
        var layout = new WindowsKeyboardLayoutService(_ => "Ambiguous", _ => -1);
        Assert.Equal(-1, layout.GetKeyCode("Ambiguous"));
        Assert.Equal(-1, layout.GetKeyCode("Key_9999"));
        var code = layout.GetKeyCode("NotAKnownKeyName");

        Assert.Equal(-1, code);
    }
}
