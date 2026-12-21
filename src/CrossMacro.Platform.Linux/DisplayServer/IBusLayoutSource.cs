using CrossMacro.Platform.Linux.Helpers;
using CrossMacro.Platform.Linux.Services.Keyboard;

namespace CrossMacro.Platform.Linux.DisplayServer;

/// <summary>
/// Detects the active keyboard layout via IBus input method daemon.
/// Works on both X11 and Wayland when IBus is the active input method.
/// </summary>
public static class IBusLayoutSource
{
    public static async Task<string?> DetectLayoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Command: ibus engine
            // Output: xkb:us::eng or xkb:tr::tur
            var output = await ProcessHelper.ExecuteCommandAsync("ibus", ["engine"], cancellationToken).ConfigureAwait(false);
            return ParseEngineOutput(output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "Error detecting IBus layout");
            return null;
        }
    }

    /// <summary>
    /// Parses the layout and variant from xkb:layout:variant:language.
    /// </summary>
    internal static string? ParseEngineOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output) ||
            !output.StartsWith("xkb:", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = output.Split(':');
        return parts.Length is 4
            ? XkbLayoutNameResolver.NormalizeLayoutCode(parts[1], parts[2])
            : null;
    }
}
