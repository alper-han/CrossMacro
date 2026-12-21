
namespace CrossMacro.Infrastructure.Services.Hotkeys;

/// <summary>
/// Parses hotkey strings into structured HotkeyMapping objects.
/// </summary>
public sealed class HotkeyParser(IKeyCodeMapper keyCodeMapper)
{
    private readonly IKeyCodeMapper _keyCodeMapper = keyCodeMapper;

    internal static string[] SplitChord(string chord)
    {
        chord = chord.Trim();
        // Older layouts emitted "Numpad+" or a localized label such as "Num +".
        // Keep that final '+' in the key name, but don't swallow empty modifier tokens.
        var count = chord.EndsWith("Numpad+", StringComparison.OrdinalIgnoreCase) || chord.EndsWith(" +", StringComparison.Ordinal)
            ? chord.AsSpan().Count('+')
            : int.MaxValue;
        return chord.Split('+', count, StringSplitOptions.TrimEntries);
    }

    public HotkeyMapping Parse(string hotkeyString)
    {
        var mapping = new HotkeyMapping();

        if (string.IsNullOrWhiteSpace(hotkeyString))
        {
            return mapping;
        }

        foreach (var part in SplitChord(hotkeyString))
        {
            if (part.Length is 0)
            {
                continue;
            }

            var keyCode = _keyCodeMapper.GetKeyCode(part);
            if (keyCode == -1)
            {
                Log.Warning("[HotkeyParser] Unknown key: {Key}", part);
                continue;
            }

            if (_keyCodeMapper.IsModifierKeyCode(keyCode))
            {
                _ = mapping.RequiredModifiers.Add(keyCode);
            }
            else
            {
                mapping.MainKey = keyCode;
            }
        }

        return mapping;
    }
}
