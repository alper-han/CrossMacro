using CrossMacro.Platform.Linux.DisplayServer.Wayland.Hyprland;
using CrossMacro.Platform.Linux.Helpers;

namespace CrossMacro.Platform.Linux.Services.Keyboard;

/// <summary>
/// Detects keyboard layout across different Linux desktop environments.
/// Uses the live XKB group on X11; otherwise prefers desktop IPC, IBus, setxkbmap, then localectl.
/// COSMIC does not expose a reliable native current-layout API yet; fallbacks cover it.
/// Wayfire native layout IPC exists but is not wired here; generic fallbacks apply until added.
/// </summary>
public class LinuxLayoutDetector : ILinuxLayoutDetector
{
    private static readonly string[] GnomeSourceTupleSeparators = ["), (", "),("];

    private readonly NiriLayoutSource _niriSource;
    private readonly bool _isHyprland;
    private readonly bool _isKde;
    private readonly bool _isGnome;
    private readonly bool _isNiri;
    private readonly bool _hasDisplay;
    private readonly bool _isX11;

    public LinuxLayoutDetector()
        : this(LinuxEnvironmentVariables.CaptureCurrentSnapshot(), new NiriLayoutSource()) { /* Empty */ }

    public LinuxLayoutDetector(ILinuxEnvironmentVariables environmentVariables)
        : this((environmentVariables ?? throw new ArgumentNullException(nameof(environmentVariables))).CaptureSnapshot(), new NiriLayoutSource()) { /* Empty */ }

    internal LinuxLayoutDetector(NiriLayoutSource niriSource)
        : this(LinuxEnvironmentVariables.CaptureCurrentSnapshot(), niriSource) { /* Empty */ }

    internal LinuxLayoutDetector(LinuxEnvironmentSnapshot environment, NiriLayoutSource niriSource)
    {
        _niriSource = niriSource ?? throw new ArgumentNullException(nameof(niriSource));
        _hasDisplay = !string.IsNullOrWhiteSpace(environment.Display);
        _isX11 = _hasDisplay && LinuxDisplaySessionClassifier.Classify(environment) is LinuxSessionType.X11;
        _isHyprland = !string.IsNullOrEmpty(environment.HyprlandInstanceSignature);
        _isKde = LinuxDisplaySessionClassifier.IsKde(environment);
        _isGnome = LinuxDisplaySessionClassifier.IsGnome(environment) || LinuxDisplaySessionClassifier.HasDesktop(environment, "UNITY");
        _isNiri = LinuxDisplaySessionClassifier.HasDesktop(environment, "NIRI") ||
                  LinuxDisplaySessionClassifier.GdmSessionContains(environment, "NIRI") ||
                  !string.IsNullOrEmpty(environment.NiriSocket);

        if (_isHyprland)
        {
            Log.Information("[LayoutDetector] Environment: Hyprland");
        }
        else if (_isKde)
        {
            Log.Information("[LayoutDetector] Environment: KDE Plasma");
        }
        else if (_isGnome)
        {
            Log.Information("[LayoutDetector] Environment: GNOME");
        }
        else if (_isNiri)
        {
            Log.Information("[LayoutDetector] Environment: Niri");
        }
        else
        {
            Log.Information("[LayoutDetector] Environment: Generic");
        }
    }

    public async Task<string?> DetectLayoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = 0;
            if (_isX11 && TryReadX11Layout(out group) is { } activeLayout)
            {
                return activeLayout;
            }

            string? layout = await TryDetectLayoutByEnvironmentAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(layout))
            {
                return layout;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var ibusLayout = await IBusLayoutSource.DetectLayoutAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ibusLayout))
            {
                return ibusLayout;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (_hasDisplay)
            {
                var query = await ProcessHelper.ExecuteCommandAsync("setxkbmap", ["-query"], cancellationToken).ConfigureAwait(false);
                if (TryParseLayoutQuery(query, group) is { } x11Layout)
                {
                    return x11Layout;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var status = await ProcessHelper.ExecuteCommandAsync("localectl", ["status"], cancellationToken).ConfigureAwait(false);
            return TryParseLayoutQuery(status, group: 0);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[LayoutDetector] Error detecting layout");
            return null;
        }
    }

    private async Task<string?> TryDetectLayoutByEnvironmentAsync(CancellationToken cancellationToken)
    {
        if (_isHyprland)
        {
            var hyprLayout = await DetectHyprlandLayoutAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(hyprLayout))
            {
                return hyprLayout;
            }
        }

        if (_isKde)
        {
            var kdeLayout = await DetectKdeLayoutAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(kdeLayout))
            {
                return kdeLayout;
            }
        }

        if (_isGnome)
        {
            var gnomeLayout = await DetectGnomeLayoutAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(gnomeLayout))
            {
                return gnomeLayout;
            }
        }

        if (_isNiri)
        {
            var niriLayout = await _niriSource.DetectLayoutAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(niriLayout))
            {
                return niriLayout;
            }
        }

        return null;
    }

    private static async Task<string?> DetectKdeLayoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            var session = await LinuxDbusSession.ConnectAsync(cancellationToken).ConfigureAwait(false);
            using (session)
            {
                var keyboard = session.CreateKdeKeyboardClient();
                return await TryResolveKdeLayoutAsync(
                    () => keyboard.GetLayoutAsync(),
                    () => keyboard.GetLayoutsListAsync(),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug("[LayoutDetector] KDE DBus failed: {Message}", ex.Message);
        }
        return null;
    }

    internal static async Task<string?> TryResolveKdeLayoutAsync(
        Func<Task<uint>> getLayoutAsync,
        Func<Task<(string shortName, string variant, string displayName)[]>> getLayoutsListAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            var index = await getLayoutAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            var layouts = await getLayoutsListAsync().WaitAsync(cancellationToken).ConfigureAwait(false);

            if (index < layouts.Length)
            {
                var (layout, variant, displayName) = layouts[index];
                if (string.IsNullOrWhiteSpace(variant) &&
                    XkbLayoutNameResolver.Default.TryResolveLayoutCode(displayName) is { } resolved &&
                    resolved.StartsWith(layout + "+", StringComparison.OrdinalIgnoreCase))
                {
                    return resolved;
                }

                return XkbLayoutNameResolver.NormalizeLayoutCode(layout, variant);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug("[LayoutDetector] KDE DBus failed: {Message}", ex.Message);
        }

        return null;
    }

    private static async Task<string?> DetectGnomeLayoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            // GNOME Shell maintains mru-sources; the legacy current index can remain at zero.
            var recent = await GetSourcesAsync("mru-sources", cancellationToken).ConfigureAwait(false);
            if (recent?.Contains('(', StringComparison.Ordinal) is true && !recent.EndsWith("[]", StringComparison.Ordinal))
            {
                return TryParseGnomeLayout(recent, index: 0);
            }

            var current = await GetSourcesAsync("current", cancellationToken).ConfigureAwait(false);
            var index = int.TryParse(current?.Split(' ').LastOrDefault(), CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            var sources = await GetSourcesAsync("sources", cancellationToken).ConfigureAwait(false);
            return TryParseGnomeLayout(sources, index);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug("[LayoutDetector] GNOME gsettings failed: {Message}", ex.Message);
        }
        return null;
    }

    private static Task<string?> GetSourcesAsync(string key, CancellationToken cancellationToken) =>
        ProcessHelper.ExecuteCommandAsync("gsettings", ["get", "org.gnome.desktop.input-sources", key], cancellationToken);

    internal static string? TryParseGnomeLayout(string? sources, int index)
    {
        if (string.IsNullOrWhiteSpace(sources) || index < 0)
        {
            return null;
        }

        var tuples = sources.Trim('[', ']').Split(GnomeSourceTupleSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (index >= tuples.Length)
        {
            return null;
        }

        var parts = tuples[index].Trim('(', ')', ' ').Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is not 2)
        {
            return null;
        }

        var id = parts[1].Trim('\'', '"');
        return parts[0].Trim('\'', '"') switch
        {
            "xkb" => XkbLayoutNameResolver.NormalizeLayoutCode(id),
            "ibus" => IBusLayoutSource.ParseEngineOutput(id),
            _ => null,
        };
    }

    private static async Task<string?> DetectHyprlandLayoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var ipcClient = new HyprlandIpcClient();
            if (!ipcClient.IsAvailable)
            {
                return null;
            }

            var json = await ipcClient.SendCommandAsync("j/devices", cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return TryParseHyprlandLayout(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug(ex, "[LayoutDetector] Hyprland IPC failed");
        }

        return null;
    }

    internal static string? TryParseHyprlandLayout(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("keyboards", out var keyboards) || keyboards.ValueKind is not JsonValueKind.Array)
        {
            return null;
        }

        string? fallback = null;
        foreach (var keyboard in keyboards.EnumerateArray())
        {
            var main = keyboard.TryGetProperty("main", out var primary) && primary.ValueKind is JsonValueKind.True;
            if (!main && fallback is not null)
            {
                continue;
            }

            var layouts = keyboard.TryGetProperty("layout", out var layout) ? layout.GetString() : null;
            var variants = keyboard.TryGetProperty("variant", out var variant) ? variant.GetString() : null;
            string? active;
            if (keyboard.TryGetProperty("active_layout_index", out var index) &&
                index.ValueKind is JsonValueKind.Number && index.TryGetInt32(out var group))
            {
                active = SelectGroup(layouts, variants, group);
            }
            else
            {
                active = keyboard.TryGetProperty("active_keymap", out var name) && name.GetString() is { } keymap
                    ? XkbLayoutNameResolver.Default.TryResolveLayoutCode(keymap)
                    : null;
                if (active is not null && !string.IsNullOrEmpty(variants) && !active.Contains('+', StringComparison.Ordinal))
                {
                    // Older Hyprland versions may give only a base name in active_keymap.
                    var values = layouts.AsSpan();
                    var position = 0;
                    foreach (var range in values.Split(','))
                    {
                        if (values[range].Trim().Equals(active, StringComparison.OrdinalIgnoreCase))
                        {
                            active = SelectGroup(layouts, variants, position);
                            break;
                        }
                        position++;
                    }
                }
                active ??= SelectGroup(layouts, variants, group: 0);
            }

            if (main && active is not null)
            {
                return active;
            }
            fallback ??= active;
        }
        return fallback;
    }

    private static string? TryReadX11Layout(out int group)
    {
        group = 0;
        var display = IntPtr.Zero;
        var data = IntPtr.Zero;
        try
        {
            display = X11Native.XOpenDisplay(display: null);
            if (display == IntPtr.Zero)
            {
                return null;
            }

            if (X11Native.XkbGetState(display, X11Native.XkbUseCoreKbd, out var state) is not 0)
            {
                return null;
            }
            group = state.Group;

            var atom = X11Native.XInternAtom(display, "_XKB_RULES_NAMES", only_if_exists: true);
            if (atom is 0)
            {
                return null;
            }

            var root = (nuint)X11Native.XDefaultRootWindow(display);
            var result = X11Native.XGetWindowProperty(display, root, atom, long_offset: 0, long_length: 1024,
                delete: false, requested_type: 0, out _, out var format, out var count, out var remaining, out data);
            return result is 0 && format is 8 && remaining is 0 && data != IntPtr.Zero
                ? TryParseX11Rules(Marshal.PtrToStringUTF8(data, (int)count), group)
                : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            Log.Debug(ex, "[LayoutDetector] X11 keyboard state unavailable");
            return null;
        }
        finally
        {
            if (data != IntPtr.Zero)
            {
                _ = X11Native.XFree(data);
            }
            if (display != IntPtr.Zero)
            {
                _ = X11Native.XCloseDisplay(display);
            }
        }
    }

    internal static string? TryParseX11Rules(string property, int group)
    {
        // Xorg stores NUL-delimited rules, model, layouts, variants and options.
        var fields = property.Split('\0');
        return fields.Length >= 4 ? SelectGroup(fields[2], fields[3], group) : null;
    }

    internal static string? TryParseLayoutQuery(string? output, int group)
    {
        string? layouts = null;
        string? variants = null;
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            var field = line.Trim();
            if (field.StartsWith("X11 ", StringComparison.OrdinalIgnoreCase))
            {
                field = field[4..];
            }
            if (field.StartsWith("layout:", StringComparison.OrdinalIgnoreCase))
            {
                layouts = field[7..].Trim().ToString();
            }
            else if (field.StartsWith("variant:", StringComparison.OrdinalIgnoreCase))
            {
                variants = field[8..].Trim().ToString();
            }
        }
        return SelectGroup(layouts, variants, group);
    }

    private static string? SelectGroup(string? layouts, string? variants, int group)
    {
        if (string.IsNullOrWhiteSpace(layouts) || group < 0)
        {
            return null;
        }

        // Keep empty variant slots: "us,tr" and ",f" describe US and Turkish F.
        var layout = layouts.Split(',').ElementAtOrDefault(group);
        var variant = variants?.Split(',').ElementAtOrDefault(group);
        return XkbLayoutNameResolver.NormalizeLayoutCode(layout, variant);
    }
}
