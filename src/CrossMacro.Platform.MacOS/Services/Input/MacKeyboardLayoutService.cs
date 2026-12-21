using CrossMacro.Platform.Abstractions.Input.Keyboard;

namespace CrossMacro.Platform.MacOS.Services.Input;

internal sealed class MacKeyboardLayoutService : IKeyboardLayoutService, IDisposable
{
    private sealed class CharacterMap
    {
        public Dictionary<char, (int KeyCode, bool Shift, bool AltGr)> Inputs { get; } = [];
        public Dictionary<char, int> ShortcutCodes { get; } = [];
        public Dictionary<int, string> ShortcutNames { get; } = [];
    }

    private CharacterMap? _characterMap;
    private readonly Lock _layoutLock = new();
    private readonly Func<bool> _isMainThread;
    private readonly SynchronizationContext? _mainThreadContext;
    private readonly Func<(IntPtr LayoutData, IntPtr KeyboardLayout, byte KeyboardType)> _loadKeyboardLayoutData;
    private readonly Func<IntPtr, ushort, uint, byte, char?> _translateKeyCode;
    private readonly ushort[] _translationBuffer = new ushort[4];

    // Cache for keyboard layout pointer
    private IntPtr _cachedKeyboardLayout = IntPtr.Zero;
    private IntPtr _cachedLayoutData = IntPtr.Zero;
    private byte _cachedKeyboardType;
    private bool _disposed;
    private readonly IDisposable? _layoutChanges;
    private int _layoutStale;

    public MacKeyboardLayoutService()
        : this(
            MacOSMainThread.IsMainThread,
            SynchronizationContext.Current,
            LoadNativeKeyboardLayoutData,
            warmOnConstruction: true,
            MacOSKeyboardLayoutChangeSubscription.Create)
    { /* Empty */ }

    internal MacKeyboardLayoutService(
        Func<bool> isMainThread,
        SynchronizationContext? mainThreadContext,
        Func<(IntPtr LayoutData, IntPtr KeyboardLayout, byte KeyboardType)> loadKeyboardLayoutData,
        bool warmOnConstruction,
        Func<Action, IDisposable?>? subscribeToLayoutChanges = null,
        Func<IntPtr, ushort, uint, byte, char?>? translateKeyCode = null)
    {
        _isMainThread = isMainThread ?? throw new ArgumentNullException(nameof(isMainThread));
        _mainThreadContext = mainThreadContext;
        _loadKeyboardLayoutData = loadKeyboardLayoutData ?? throw new ArgumentNullException(nameof(loadKeyboardLayoutData));
        _translateKeyCode = translateKeyCode ?? TranslateNativeKeyCode;
        _layoutChanges = subscribeToLayoutChanges?.Invoke(() => Volatile.Write(ref _layoutStale, 1));

        if (warmOnConstruction && _isMainThread())
        {
            _ = LoadAndCacheKeyboardLayoutData();
        }
    }

    public string GetKeyName(int keyCode)
    {
        var semanticName = GetSemanticKeyName(keyCode);
        if (semanticName is not null)
        {
            return semanticName;
        }

        if (KeyMap.ToMacKey(keyCode) is not KeyMap.UnmappedKey &&
            GetCharacterMap() is { } map && map.ShortcutNames.TryGetValue(keyCode, out var name))
        {
            return name;
        }

        return $"Key{keyCode.ToString(CultureInfo.InvariantCulture)}";
    }

    public int GetKeyCode(string keyName)
    {
        ArgumentNullException.ThrowIfNull(keyName);

        if (TryGetModifierKeyCode(keyName, out var modCode))
        {
            return modCode;
        }

        if (TryGetFunctionKeyCode(keyName, out var fnCode))
        {
            return fnCode;
        }

        var special = GetSpecialKeyCode(keyName);
        if (special != -1)
        {
            return special;
        }

        if (keyName.StartsWith("Key", StringComparison.Ordinal))
        {
            return int.TryParse(keyName.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var code)
                && KeyMap.ToMacKey(code) is not KeyMap.UnmappedKey ? code : -1;
        }

        if (keyName.Length is 1 && GetCharacterMap() is { } map)
        {
            if (map.ShortcutCodes.TryGetValue(char.ToUpperInvariant(keyName[0]), out var code))
            {
                return code;
            }

            // Older shortcuts can refer to a character produced only with Shift or Option.
            return map.Inputs.TryGetValue(keyName[0], out var input) ? input.KeyCode : -1;
        }

        return -1;
    }

    private static bool TryGetModifierKeyCode(string keyName, out int code)
        => MacKeyboardLayoutPolicy.TryGetModifierKeyCode(keyName, out code);

    private static bool TryGetFunctionKeyCode(string keyName, out int code)
        => MacKeyboardLayoutPolicy.TryGetFunctionKeyCode(keyName, out code);

    private static int GetSpecialKeyCode(string keyName) => MacKeyboardLayoutPolicy.GetSpecialKeyCode(keyName);

    private static string? GetSemanticKeyName(int keyCode)
        => MacKeyboardLayoutPolicy.GetSemanticKeyName(keyCode);

    public char? GetCharFromKeyCode(int keyCode, bool leftShift, bool rightShift, bool rightAlt, bool leftAlt, bool leftCtrl, bool capsLock)
    {
        bool shift = leftShift || rightShift;
        bool option = leftAlt || rightAlt; // Option key on Mac

        // Don't produce chars for modifiers
        if (IsModifier(keyCode))
        {
            return null;
        }

        // Space special case
        if (keyCode is InputEventCode.KEY_SPACE)
        {
            return ' ';
        }

        // Convert evdev code to Mac key code
        ushort macKeyCode = KeyMap.ToMacKey(keyCode);
        if (macKeyCode is KeyMap.UnmappedKey || GetKeyboardLayoutData() == IntPtr.Zero)
        {
            return null;
        }

        uint modifierState = BuildUCKeyModifierState(shift, option, capsLock, leftCtrl);
        lock (_layoutLock)
        {
            return _cachedKeyboardLayout == IntPtr.Zero
                ? null
                : _translateKeyCode(_cachedKeyboardLayout, macKeyCode, modifierState, _cachedKeyboardType);
        }
    }

    private static uint BuildUCKeyModifierState(bool shift, bool option, bool capsLock, bool leftCtrl)
        => MacKeyboardLayoutPolicy.BuildUCKeyModifierState(shift, option, capsLock, leftCtrl);

    private char? TranslateNativeKeyCode(IntPtr layout, ushort macKeyCode, uint modifierState, byte keyboardType)
    {
        uint deadKeyState = 0;
        int result = CoreGraphics.UCKeyTranslate(
            layout,
            macKeyCode,
            CoreGraphics.kUCKeyActionDown,
            modifierState,
            keyboardType,
            CoreGraphics.kUCKeyTranslateNoDeadKeysMask,
            ref deadKeyState,
            (nuint)_translationBuffer.Length,
            out nuint actualLength,
            _translationBuffer);

        char translated = (char)_translationBuffer[0];
        if (result is 0 && actualLength > 0 && !char.IsControl(translated))
        {
            return translated;
        }

        return null;
    }

    public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c)
    {
        return GetCharacterMap() is { } map && map.Inputs.TryGetValue(c, out var input) ? input : null;
    }

    private CharacterMap? GetCharacterMap()
    {
        // Observe notifications even on a cache hit. Loading may dispatch to the main
        // thread, so do it before taking the lock for the complete translation pass.
        if (GetKeyboardLayoutData() == IntPtr.Zero)
        {
            return null;
        }

        lock (_layoutLock)
        {
            return _cachedKeyboardLayout == IntPtr.Zero ? null : _characterMap ??= BuildCharacterMap();
        }
    }

    private CharacterMap BuildCharacterMap()
    {
        var map = new CharacterMap();
        for (int code = 1; code < 128; code++)
        {
            var macKeyCode = KeyMap.ToMacKey(code);
            if (macKeyCode is KeyMap.UnmappedKey || IsModifier(code))
            {
                continue;
            }

            AddCharacter(map, code, macKeyCode, shift: false, option: false);
            AddCharacter(map, code, macKeyCode, shift: true, option: false);
            AddCharacter(map, code, macKeyCode, shift: false, option: true);
            AddCharacter(map, code, macKeyCode, shift: true, option: true);
        }

        return map;
    }

    private void AddCharacter(CharacterMap map, int code, ushort macKeyCode, bool shift, bool option)
    {
        var state = BuildUCKeyModifierState(shift, option, capsLock: false, leftCtrl: false);
        var character = code is InputEventCode.KEY_SPACE
            ? ' '
            : _translateKeyCode(_cachedKeyboardLayout, macKeyCode, state, _cachedKeyboardType);
        if (character is not { } c)
        {
            return;
        }

        // Text keeps the first exact translation, including its modifiers. Shortcut
        // labels come only from unmodified keys without a dedicated semantic name.
        _ = map.Inputs.TryAdd(c, (code, shift, option));
        if (shift || option || char.IsWhiteSpace(c) || char.IsControl(c) || GetSemanticKeyName(code) is not null)
        {
            return;
        }

        var label = char.ToUpperInvariant(c);
        if (map.ShortcutCodes.TryAdd(label, code))
        {
            map.ShortcutNames.Add(code, label.ToString());
        }
    }

    private IntPtr GetKeyboardLayoutData()
    {
        lock (_layoutLock)
        {
            if (_disposed)
            {
                return IntPtr.Zero;
            }

            if (Interlocked.Exchange(ref _layoutStale, 0) is not 0)
            {
                ReleaseCachedLayout();
            }

            if (_cachedKeyboardLayout != IntPtr.Zero)
            {
                return _cachedKeyboardLayout;
            }
        }

        if (_isMainThread())
        {
            return LoadAndCacheKeyboardLayoutData();
        }

        if (_mainThreadContext is null)
        {
            return IntPtr.Zero;
        }

        IntPtr layoutData = IntPtr.Zero;
        try
        {
            _mainThreadContext.Send(_ => layoutData = LoadAndCacheKeyboardLayoutData(), state: null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return IntPtr.Zero;
        }

        return layoutData;
    }

    private IntPtr LoadAndCacheKeyboardLayoutData()
    {
        lock (_layoutLock)
        {
            if (_disposed)
            {
                return IntPtr.Zero;
            }

            if (_cachedKeyboardLayout != IntPtr.Zero)
            {
                return _cachedKeyboardLayout;
            }

            if (!_isMainThread())
            {
                return IntPtr.Zero;
            }

            var layoutData = _loadKeyboardLayoutData();
            _cachedLayoutData = layoutData.LayoutData;
            _cachedKeyboardLayout = layoutData.KeyboardLayout;
            _cachedKeyboardType = layoutData.KeyboardType;
            return _cachedKeyboardLayout;
        }
    }

    private static (IntPtr LayoutData, IntPtr KeyboardLayout, byte KeyboardType) LoadNativeKeyboardLayoutData()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return default;
        }

        IntPtr inputSource = IntPtr.Zero;
        IntPtr retainedLayoutData = IntPtr.Zero;

        try
        {
            inputSource = AcquireInputSource();
            if (inputSource == IntPtr.Zero)
            {
                return default;
            }

            // Get the property key for keyboard layout data
            IntPtr propertyKey = CoreGraphics.kTISPropertyUnicodeKeyLayoutData;
            if (propertyKey == IntPtr.Zero)
            {
                ReleaseInputSource(ref inputSource);
                return default;
            }

            // Get the layout data
            IntPtr layoutData = CoreGraphics.TISGetInputSourceProperty(inputSource, propertyKey);
            if (layoutData == IntPtr.Zero)
            {
                ReleaseInputSource(ref inputSource);
                return default;
            }

            retainedLayoutData = CoreFoundation.CFRetain(layoutData);
            if (retainedLayoutData == IntPtr.Zero)
            {
                ReleaseInputSource(ref inputSource);
                return default;
            }

            // Get the actual byte pointer from CFData
            var keyboardLayout = CoreFoundation.CFDataGetBytePtr(retainedLayoutData);
            if (keyboardLayout == IntPtr.Zero)
            {
                CleanupKeyboardResources(ref inputSource, ref retainedLayoutData);
                return default;
            }

            var keyboardType = CoreGraphics.LMGetKbdType();
            ReleaseInputSource(ref inputSource);
            return (retainedLayoutData, keyboardLayout, keyboardType);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CleanupKeyboardResources(ref inputSource, ref retainedLayoutData);
            return default;
        }
    }

    private static IntPtr AcquireInputSource()
    {
        IntPtr inputSource = CoreGraphics.TISCopyCurrentKeyboardLayoutInputSource();
        if (inputSource == IntPtr.Zero)
        {
            inputSource = CoreGraphics.TISCopyCurrentKeyboardInputSource();
        }

        return inputSource;
    }

    private static void CleanupKeyboardResources(ref IntPtr inputSource, ref IntPtr retainedLayoutData)
    {
        if (retainedLayoutData != IntPtr.Zero)
        {
            ReleaseLayoutData(ref retainedLayoutData);
        }

        if (inputSource != IntPtr.Zero)
        {
            ReleaseInputSource(ref inputSource);
        }
    }

    private static void ReleaseInputSource(ref IntPtr inputSource)
    {
        if (inputSource == IntPtr.Zero)
        {
            return;
        }

        var sourceToRelease = inputSource;
        inputSource = IntPtr.Zero;
        CoreFoundation.CFRelease(sourceToRelease);
    }

    private static void ReleaseLayoutData(ref IntPtr layoutData)
    {
        if (layoutData == IntPtr.Zero)
        {
            return;
        }

        var dataToRelease = layoutData;
        layoutData = IntPtr.Zero;
        CoreFoundation.CFRelease(dataToRelease);
    }

    private static bool IsModifier(int keyCode)
        => MacKeyboardLayoutPolicy.IsModifier(keyCode);

    public void Dispose()
    {
        _layoutChanges?.Dispose();

        lock (_layoutLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseCachedLayout();
        }

        GC.SuppressFinalize(this);
    }

    private void ReleaseCachedLayout()
    {
        if (_cachedLayoutData != IntPtr.Zero && OperatingSystem.IsMacOS())
        {
            CoreFoundation.CFRelease(_cachedLayoutData);
        }

        _cachedLayoutData = IntPtr.Zero;
        _cachedKeyboardLayout = IntPtr.Zero;
        _cachedKeyboardType = 0;
        _characterMap = null;
    }
}
