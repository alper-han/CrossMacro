using System.Collections.Frozen;
using CrossMacro.Platform.Abstractions.Input.Keyboard;
using CrossMacro.Platform.Windows.Helpers;

namespace CrossMacro.Platform.Windows.Services.Input;

internal sealed class WindowsKeyboardLayoutService : IKeyboardLayoutService
{
    private const byte KeyDownState = 0x80;
    private const byte KeyToggledState = 0x01;
    private const int ScanCodeToLParamShift = 16;
    private const int ExtendedKeyMask = 1 << 24;
    private const int KeyNameBufferSize = 256;
    private const int UnicodeBufferSize = 5;
    private const int KeyStateSize = 256;

    // Key codes distinguish main Enter from keypad Enter even though both use VK_RETURN.
    private static readonly FrozenDictionary<int, string> FixedKeyNames = BuildFixedKeyNames();
    private static readonly FrozenDictionary<string, int> FixedKeyCodes =
        FixedKeyNames.ToFrozenDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    private readonly Func<int, string?> _readKeyName;
    private readonly Func<char, int> _getCharacterCode;

    public WindowsKeyboardLayoutService()
        : this(ReadNativeKeyName, GetCharacterCode)
    {
    }

    internal WindowsKeyboardLayoutService(Func<int, string?> readKeyName, Func<char, int> getCharacterCode)
    {
        _readKeyName = readKeyName;
        _getCharacterCode = getCharacterCode;
    }

    private static FrozenDictionary<int, string> BuildFixedKeyNames()
    {
        var names = new Dictionary<int, string>
        {
            [InputEventCode.KEY_ENTER] = "Enter",
            [InputEventCode.KEY_SPACE] = "Space",
            [InputEventCode.KEY_ESC] = "Escape",
            [InputEventCode.KEY_TAB] = "Tab",
            [InputEventCode.KEY_BACKSPACE] = "Backspace",
            [InputEventCode.KEY_INSERT] = "Insert",
            [InputEventCode.KEY_DELETE] = "Delete",
            [InputEventCode.KEY_HOME] = "Home",
            [InputEventCode.KEY_END] = "End",
            [InputEventCode.KEY_PAGEUP] = "PageUp",
            [InputEventCode.KEY_PAGEDOWN] = "PageDown",
            [InputEventCode.KEY_UP] = "Up",
            [InputEventCode.KEY_DOWN] = "Down",
            [InputEventCode.KEY_LEFT] = "Left",
            [InputEventCode.KEY_RIGHT] = "Right",

            [InputEventCode.KEY_KPENTER] = "NumpadEnter",
            [InputEventCode.KEY_KPPLUS] = "NumpadPlus",
            [InputEventCode.KEY_KPMINUS] = "Numpad-",
            [InputEventCode.KEY_KPASTERISK] = "Numpad*",
            [InputEventCode.KEY_KPSLASH] = "Numpad/",
            [InputEventCode.KEY_KPDOT] = "Numpad.",

            [InputEventCode.KEY_PAUSE] = "Pause",
            [InputEventCode.KEY_SYSRQ] = "PrintScreen",
            [InputEventCode.KEY_NUMLOCK] = "NumLock",
            [InputEventCode.KEY_SCROLLLOCK] = "ScrollLock",
            [InputEventCode.KEY_CAPSLOCK] = "CapsLock",
            [InputEventCode.KEY_LEFTSHIFT] = "LeftShift",
            [InputEventCode.KEY_RIGHTSHIFT] = "RightShift",
            [InputEventCode.KEY_LEFTCTRL] = "LeftCtrl",
            [InputEventCode.KEY_RIGHTCTRL] = "RightCtrl",
            [InputEventCode.KEY_LEFTALT] = "LeftAlt",
            [InputEventCode.KEY_RIGHTALT] = "RightAlt",
            [InputEventCode.KEY_LEFTMETA] = "LeftWin",
            [InputEventCode.KEY_RIGHTMETA] = "RightWin",
            [InputEventCode.KEY_MENU] = "Menu",

            [InputEventCode.KEY_MUTE] = "VolumeMute",
            [InputEventCode.KEY_VOLUMEDOWN] = "VolumeDown",
            [InputEventCode.KEY_VOLUMEUP] = "VolumeUp",
            [InputEventCode.KEY_PLAYPAUSE] = "PlayPause",
            [InputEventCode.KEY_NEXTSONG] = "MediaNext",
            [InputEventCode.KEY_PREVIOUSSONG] = "MediaPrev",
            [InputEventCode.KEY_STOPCD] = "MediaStop",
            [InputEventCode.KEY_WWW] = "BrowserHome",
            [InputEventCode.KEY_MAIL] = "LaunchMail",
            [InputEventCode.KEY_OPEN] = "LaunchApp1",
            [InputEventCode.KEY_PROPS] = "LaunchApp2",
            [InputEventCode.KEY_HANGUEL] = "Hangul",
            [InputEventCode.KEY_HANJA] = "Hanja",
            [InputEventCode.KEY_STOP] = "Stop",
            [InputEventCode.KEY_COPY] = "Copy",
            [InputEventCode.KEY_PASTE] = "Paste",
            [InputEventCode.KEY_CUT] = "Cut",
            [InputEventCode.KEY_UNDO] = "Undo",
            [InputEventCode.KEY_FIND] = "Find",
            [InputEventCode.KEY_HELP] = "Help",
        };

        for (ushort vk = VirtualKey.Numpad0; vk <= VirtualKey.Numpad9; vk++)
        {
            names.Add(WindowsKeyMap.GetEvdevCode(vk), "Numpad" + (vk - VirtualKey.Numpad0).ToString(CultureInfo.InvariantCulture));
        }

        for (ushort vk = VirtualKey.F1; vk <= VirtualKey.F24; vk++)
        {
            names.Add(WindowsKeyMap.GetEvdevCode(vk), "F" + (vk - VirtualKey.F1 + 1).ToString(CultureInfo.InvariantCulture));
        }

        return names.ToFrozenDictionary();
    }

    public string GetKeyName(int keyCode)
    {
        if (FixedKeyNames.TryGetValue(keyCode, out var fixedName))
        {
            return fixedName;
        }

        // A dead key or a duplicate label (e.g. two backslash keys) cannot identify a shortcut.
        if (WindowsKeyMap.GetVirtualKey(keyCode) is not 0 && _readKeyName(keyCode) is { Length: 1 } name &&
            !char.IsWhiteSpace(name[0]) && !char.IsControl(name[0]) && _getCharacterCode(name[0]) == keyCode)
        {
            return name;
        }

        return $"Key_{keyCode.ToString(CultureInfo.InvariantCulture)}";
    }

    private static string? ReadNativeKeyName(int keyCode)
    {
        ushort vk = WindowsKeyMap.GetVirtualKey(keyCode);
        uint scanCode = User32.MapVirtualKey(vk, User32.MAPVK_VK_TO_VSC);
        if (scanCode is 0)
        {
            return null;
        }

        int lParam = (int)(scanCode << ScanCodeToLParamShift);

        if (WindowsKeyMap.NeedsExtendedFlag(keyCode))
        {
            lParam |= ExtendedKeyMask;
        }

        Span<char> buffer = stackalloc char[KeyNameBufferSize];
        int length = User32.GetKeyNameTextW(lParam, ref MemoryMarshal.GetReference(buffer), buffer.Length);

        return length > 0 ? new string(buffer[..length]) : null;
    }

    private static int GetCharacterCode(char character)
    {
        var (vk, _, _) = GetVkForChar(character);
        var code = WindowsKeyMap.GetEvdevCode((ushort)vk);
        return code is 0 ? -1 : code;
    }

    public int GetKeyCode(string keyName)
    {
        ArgumentNullException.ThrowIfNull(keyName);
        if (FixedKeyCodes.TryGetValue(keyName, out var code))
        {
            return code;
        }

        if (keyName.StartsWith("Key_", StringComparison.Ordinal))
        {
            return int.TryParse(keyName.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out code)
                && WindowsKeyMap.GetVirtualKey(code) is not 0 && !FixedKeyNames.ContainsKey(code) ? code : -1;
        }

        if (keyName.Length is 1 && _getCharacterCode(keyName[0]) is > 0 and var characterCode)
        {
            return characterCode;
        }

        return ResolveLegacyName(keyName);
    }

    // Before stable names, shortcuts stored GetKeyNameTextW labels in the user's layout.
    private int ResolveLegacyName(string keyName)
    {
        var match = -1;
        foreach (var code in FixedKeyNames.Keys)
        {
            if (InputEventCode.IsModifierKey(code) ||
                !keyName.Equals(_readKeyName(code), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != -1)
            {
                // Older captures used non-extended VK_RETURN for both Enter keys.
                if (match is not (InputEventCode.KEY_ENTER or InputEventCode.KEY_KPENTER) ||
                    code is not (InputEventCode.KEY_ENTER or InputEventCode.KEY_KPENTER))
                {
                    return -1;
                }

                match = InputEventCode.KEY_ENTER;
                continue;
            }

            match = code;
        }

        return match;
    }

    public char? GetCharFromKeyCode(int keyCode, bool leftShift, bool rightShift, bool rightAlt, bool leftAlt, bool leftCtrl, bool capsLock)
    {
        ushort vk = WindowsKeyMap.GetVirtualKey(keyCode);
        if (vk is 0)
        {
            return null;
        }

        uint scanCode = User32.MapVirtualKey(vk, User32.MAPVK_VK_TO_VSC);
        byte[] keyState = BuildKeyState(leftShift, rightShift, rightAlt, leftAlt, leftCtrl, capsLock);
        IntPtr layout = ResolveKeyboardLayout();

        Span<char> buffer = stackalloc char[UnicodeBufferSize];
        int result = User32.ToUnicodeEx(vk, scanCode, keyState, ref MemoryMarshal.GetReference(buffer), buffer.Length, 0, layout);

        return result > 0 ? buffer[0] : null;
    }

    private static byte[] BuildKeyState(bool leftShift, bool rightShift, bool rightAlt, bool leftAlt, bool leftCtrl, bool capsLock)
    {
        byte[] keyState = new byte[KeyStateSize];

        if (leftShift)
        {
            keyState[VirtualKey.Shift] = KeyDownState;
            keyState[VirtualKey.LeftShift] = KeyDownState;
        }

        if (rightShift)
        {
            keyState[VirtualKey.Shift] = KeyDownState;
            keyState[VirtualKey.RightShift] = KeyDownState;
        }

        if (leftCtrl)
        {
            keyState[VirtualKey.Control] = KeyDownState;
            keyState[VirtualKey.LeftControl] = KeyDownState;
        }

        if (leftAlt)
        {
            keyState[VirtualKey.Menu] = KeyDownState;
            keyState[VirtualKey.LeftMenu] = KeyDownState;
        }

        // AltGr reaches the layout as Ctrl+Alt with the right Alt key down.
        if (rightAlt)
        {
            keyState[VirtualKey.Control] = KeyDownState;
            keyState[VirtualKey.Menu] = KeyDownState;
            keyState[VirtualKey.LeftControl] = KeyDownState;
            keyState[VirtualKey.RightMenu] = KeyDownState;
        }

        if (capsLock)
        {
            keyState[VirtualKey.Capital] = KeyToggledState;
        }

        return keyState;
    }

    /// <summary>
    /// The layout of the foreground window's thread, which decides what typed text produces, falling back to this thread's layout
    /// when the foreground window's is unavailable. Used by every key-to-character and character-to-key lookup so the two directions agree.
    /// </summary>
    private static IntPtr ResolveKeyboardLayout()
    {
        IntPtr hwnd = User32.GetForegroundWindow();
        uint threadId = User32.GetWindowThreadProcessId(hwnd, IntPtr.Zero);
        IntPtr layout = User32.GetKeyboardLayout(threadId);
        return layout == IntPtr.Zero ? User32.GetKeyboardLayout(0) : layout;
    }

    public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c)
    {
        var result = GetVkForChar(c);
        if (result.vk is 0)
        {
            return null;
        }

        int evdev = WindowsKeyMap.GetEvdevCode((ushort)result.vk);
        if (evdev is 0)
        {
            return null;
        }

        return (evdev, result.shift, result.altGr);
    }

    private static (int vk, bool shift, bool altGr) GetVkForChar(char c)
    {
        short scanResult = User32.VkKeyScanEx(c, ResolveKeyboardLayout());

        if (scanResult == -1)
        {
            return (0, false, false);
        }

        int vk = scanResult & 0xFF;
        int shiftState = (scanResult >> 8) & 0xFF;

        bool shift = (shiftState & 1) is not 0;
        bool ctrl = (shiftState & 2) is not 0;
        bool alt = (shiftState & 4) is not 0;

        bool altGr = ctrl && alt;

        return (vk, shift, altGr);
    }
}
