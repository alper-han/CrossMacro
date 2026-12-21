using CrossMacro.Platform.Linux.Native.Xkb;

namespace CrossMacro.Platform.Linux.Services.Keyboard;

/// <summary>
/// Manages XKB context, keymap, and state for character-to-keycode translation.
/// Handles modifier state tracking and maintains a character input cache.
/// </summary>
public sealed class XkbStateManager : IXkbStateManager
{
    private IntPtr _xkbState;
    private readonly Lock _lock = new();
    private bool _disposed;

    private int _generation;
    private uint _modIndexShift;
    private uint _modIndexLock;
    private uint _modIndexAltGr;

    private Dictionary<char, (int KeyCode, bool Shift, bool AltGr)>? _charToInputCache;

    public bool IsInitialized
    {
        get
        {
            lock (_lock)
            {
                return _xkbState != IntPtr.Zero;
            }
        }
    }

    public int Generation
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    public void Initialize(string? layout)
    {
        layout = string.IsNullOrWhiteSpace(layout) ? "us" : layout.Trim();
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var context = IntPtr.Zero;
            var keymap = IntPtr.Zero;
            var state = IntPtr.Zero;
            try
            {
                Log.Information("[XkbStateManager] Initializing with layout: {Layout}", layout);
                context = XkbNative.xkb_context_new(XkbNative.XKB_CONTEXT_NO_FLAGS);
                if (context == IntPtr.Zero)
                {
                    Log.LogError("[XkbStateManager] Failed to create xkb context");
                    return;
                }

                var separator = layout.IndexOf('+', StringComparison.Ordinal);
                var rules = new XkbNative.xkb_rule_names
                {
                    layout = separator < 0 ? layout : layout[..separator],
                    variant = separator < 0 ? null : layout[(separator + 1)..],
                };
                keymap = XkbNative.xkb_keymap_new_from_names(context, ref rules, XkbNative.XKB_KEYMAP_COMPILE_NO_FLAGS);
                if (keymap == IntPtr.Zero)
                {
                    Log.LogError("[XkbStateManager] Failed to create xkb keymap");
                    return;
                }

                state = XkbNative.xkb_state_new(keymap);
                if (state == IntPtr.Zero)
                {
                    Log.LogError("[XkbStateManager] Failed to create xkb state");
                    return;
                }

                var shift = GetModIndex(keymap, "Shift");
                var capsLock = GetModIndex(keymap, "Lock", "Caps_Lock");
                var altGr = GetModIndex(keymap, "ISO_Level3_Shift", "Mod5", "AltGr", "RAlt");

                // Publish only a complete replacement; a failed refresh must leave the old map usable.
                (_xkbState, state) = (state, _xkbState);
                _modIndexShift = shift;
                _modIndexLock = capsLock;
                _modIndexAltGr = altGr;
                _charToInputCache = null;
                _generation++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogError(ex, "[XkbStateManager] Error initializing XKB");
            }
            finally
            {
                // XKB state retains the keymap, which in turn retains the context.
                if (state != IntPtr.Zero)
                {
                    XkbNative.xkb_state_unref(state);
                }
                if (keymap != IntPtr.Zero)
                {
                    XkbNative.xkb_keymap_unref(keymap);
                }
                if (context != IntPtr.Zero)
                {
                    XkbNative.xkb_context_unref(context);
                }
            }
        }
    }

    public string? GetUtf8String(uint keycode)
    {
        lock (_lock)
        {
            if (_xkbState == IntPtr.Zero)
            {
                return null;
            }

            return XkbNative.GetUtf8String(_xkbState, keycode);
        }
    }

    public char? GetCharFromKeyCode(int keyCode, bool shift, bool altGr, bool capsLock)
    {
        // Modifiers don't produce characters
        if (IsModifier(keyCode))
        {
            return null;
        }

        if (keyCode is InputEventCode.KEY_SPACE)
        {
            return ' '; // Space
        }

        lock (_lock)
        {
            if (_xkbState == IntPtr.Zero)
            {
                return null;
            }

            _ = XkbNative.xkb_state_update_mask(_xkbState, 0, 0, 0, 0, 0, 0);

            uint depressedMods = 0;
            if (shift && _modIndexShift != XkbNative.XKB_MOD_INVALID)
            {
                depressedMods |= 1u << (int)_modIndexShift;
            }

            if (altGr && _modIndexAltGr != XkbNative.XKB_MOD_INVALID)
            {
                depressedMods |= 1u << (int)_modIndexAltGr;
            }

            uint lockedMods = 0;
            if (capsLock && _modIndexLock != XkbNative.XKB_MOD_INVALID)
            {
                lockedMods |= 1u << (int)_modIndexLock;
            }

            _ = XkbNative.xkb_state_update_mask(_xkbState, depressedMods, 0, lockedMods, 0, 0, 0);
            var utf8 = XkbNative.GetUtf8String(_xkbState, X11InputCodes.ToX11Keycode(keyCode));
            _ = XkbNative.xkb_state_update_mask(_xkbState, 0, 0, 0, 0, 0, 0);

            if (!string.IsNullOrEmpty(utf8) && utf8.Length is 1)
            {
                return utf8[0];
            }
        }
        return null;
    }

    public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c)
    {
        lock (_lock)
        {
            if (_charToInputCache is null)
            {
                BuildCharInputCache();
            }

            return _charToInputCache!.TryGetValue(c, out var input) ? input : null;
        }
    }

    private static uint GetModIndex(IntPtr keymap, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            var idx = XkbNative.xkb_keymap_mod_get_index(keymap, name);
            if (idx != XkbNative.XKB_MOD_INVALID)
            {
                return idx;
            }
        }
        return XkbNative.XKB_MOD_INVALID;
    }

    private void BuildCharInputCache()
    {
        _charToInputCache = [];
        for (int code = 1; code < 255; code++)
        {
            if (IsModifier(code))
            {
                continue;
            }

            TryAddCharToCache(code, shift: false, altGr: false);
            TryAddCharToCache(code, shift: true, altGr: false);
            TryAddCharToCache(code, shift: false, altGr: true);
            TryAddCharToCache(code, shift: true, altGr: true);
        }
    }

    private void TryAddCharToCache(int code, bool shift, bool altGr)
    {
        var c = GetCharFromKeyCode(code, shift, altGr, capsLock: false);
        if (c is not null && !_charToInputCache!.ContainsKey(c.Value))
        {
            _charToInputCache[c.Value] = (code, shift, altGr);
        }
    }

    private static bool IsModifier(int keyCode) => InputEventCode.IsModifierKey(keyCode);

    public void Dispose()
    {
        // Unref under _lock to avoid racing a background Initialize; _disposed makes later
        // Initialize calls no-ops.
        lock (_lock)
        {
            _disposed = true;
            _charToInputCache = null;
            if (_xkbState != IntPtr.Zero)
            {
                XkbNative.xkb_state_unref(_xkbState);
                _xkbState = IntPtr.Zero;
            }
        }
    }
}
