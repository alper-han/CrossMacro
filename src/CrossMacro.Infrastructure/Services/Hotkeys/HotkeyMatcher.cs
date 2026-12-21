
namespace CrossMacro.Infrastructure.Services.Hotkeys;

/// <summary>
/// Matches input key codes against configured hotkey mappings. A mapping that fired is ignored
/// again for <see cref="DebounceInterval"/> so key repeat cannot trigger it twice.
/// </summary>
public sealed class HotkeyMatcher(TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan DebounceInterval = TimeSpan.FromMilliseconds(300);

    private readonly Dictionary<string, long> _lastPressTimestamps = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>True when the key and exactly the required modifiers are down and the action is not debounced.</summary>
    public bool TryMatch(int keyCode, IReadOnlySet<int> modifiers, HotkeyMapping mapping, string actionName)
    {
        ArgumentNullException.ThrowIfNull(modifiers);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(actionName);

        if (mapping.MainKey != keyCode || !ModifiersMatch(modifiers, mapping.RequiredModifiers))
        {
            return false;
        }

        var now = _timeProvider.GetTimestamp();
        using (_lock.EnterScope())
        {
            if (_lastPressTimestamps.TryGetValue(actionName, out var last)
                && _timeProvider.GetElapsedTime(last, now) < DebounceInterval)
            {
                return false;
            }

            _lastPressTimestamps[actionName] = now;
        }

        return true;
    }

    private static bool ModifiersMatch(IReadOnlySet<int> pressed, ISet<int> required)
    {
        if (pressed.Count != required.Count)
        {
            return false;
        }

        foreach (var code in required)
        {
            if (pressed.Contains(code))
            {
                continue;
            }

            // Ctrl, Shift and Super are captured without a side. Alt and AltGr are distinct.
            var right = code switch
            {
                InputEventCode.KEY_LEFTCTRL => InputEventCode.KEY_RIGHTCTRL,
                InputEventCode.KEY_LEFTSHIFT => InputEventCode.KEY_RIGHTSHIFT,
                InputEventCode.KEY_LEFTMETA => InputEventCode.KEY_RIGHTMETA,
                _ => -1,
            };
            if (right is -1 || required.Contains(right) || !pressed.Contains(right))
            {
                return false;
            }
        }

        return true;
    }
}
