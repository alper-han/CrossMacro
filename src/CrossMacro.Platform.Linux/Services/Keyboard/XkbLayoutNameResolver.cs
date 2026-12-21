using System.Xml.Linq;

namespace CrossMacro.Platform.Linux.Services.Keyboard;

internal sealed class XkbLayoutNameResolver
{
    internal static XkbLayoutNameResolver Default { get; } = new(DefaultRulesPaths());

    private static string[] DefaultRulesPaths()
    {
        var root = Environment.GetEnvironmentVariable("XKB_CONFIG_ROOT");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = "/usr/share/X11/xkb";
        }

        return [Path.Combine(root, "rules", "evdev.xml"), Path.Combine(root, "rules", "base.xml")];
    }

    private static readonly Dictionary<string, string> KnownLayoutNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["English (US)"] = "us",
        ["English (UK)"] = "gb",
        ["Turkish"] = "tr",
        ["German"] = "de",
        ["French"] = "fr",
        ["Spanish"] = "es",
        ["Italian"] = "it",
        ["Russian"] = "ru",
        ["Portuguese"] = "pt",
        ["Arabic"] = "ara",
        ["Chinese"] = "cn",
        ["Japanese"] = "jp",
    };

    // Descriptions are queried on every layout poll. Load the registry only on first use.
    private readonly Lazy<Dictionary<string, string>> _layouts;

    internal XkbLayoutNameResolver(IReadOnlyList<string> rulesPaths)
    {
        ArgumentNullException.ThrowIfNull(rulesPaths);
        _layouts = new(() =>
        {
            var layouts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in rulesPaths)
            {
                LoadRules(layouts, path);
            }
            return layouts;
        });
    }

    public string? TryResolveLayoutCode(string layoutName)
    {
        if (string.IsNullOrWhiteSpace(layoutName))
        {
            return null;
        }

        var name = layoutName.Trim();
        if (name.Length is 2 or 3 || name.Contains('+', StringComparison.Ordinal))
        {
            return NormalizeLayoutCode(name);
        }

        return KnownLayoutNames.TryGetValue(name, out var knownLayout)
            ? knownLayout
            : _layouts.Value.GetValueOrDefault(name);
    }

    private static void LoadRules(Dictionary<string, string> layouts, string rulesPath)
    {
        if (!File.Exists(rulesPath))
        {
            return;
        }

        try
        {
            var document = XDocument.Load(rulesPath);
            foreach (var layoutElement in document.Descendants("layout"))
            {
                var item = layoutElement.Element("configItem");
                var layoutCode = NormalizeLayoutCode(item?.Element("name")?.Value);
                if (layoutCode is null)
                {
                    continue;
                }

                _ = layouts.TryAdd(layoutCode, layoutCode);
                if (item?.Element("description")?.Value is { } description)
                {
                    _ = layouts.TryAdd(description, layoutCode);
                }

                foreach (var variantElement in layoutElement.Descendants("variant"))
                {
                    var variant = variantElement.Element("configItem");
                    if (variant?.Element("description")?.Value is { } variantDescription &&
                        variant.Element("name")?.Value is { } variantName &&
                        NormalizeLayoutCode(layoutCode, variantName) is { } code)
                    {
                        _ = layouts.TryAdd(variantDescription, code);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            Log.Debug("[XkbLayoutNameResolver] Failed to parse XKB rules file {Path}: {Message}", rulesPath, ex.Message);
        }
    }

    internal static string? NormalizeLayoutCode(string? layout, string? variant = null)
    {
        if (string.IsNullOrWhiteSpace(layout))
        {
            return null;
        }

        var separator = layout.IndexOf('+', StringComparison.Ordinal);
        if (separator >= 0 && string.IsNullOrWhiteSpace(variant))
        {
            variant = layout[(separator + 1)..];
            layout = layout[..separator];
        }

        layout = layout.Trim();
        variant = variant?.Trim();
        if (layout.Length is 0 || !IsIdentifier(layout) || (!string.IsNullOrEmpty(variant) && !IsIdentifier(variant)))
        {
            return null;
        }

        layout = layout.ToLowerInvariant();
        return string.IsNullOrEmpty(variant) ? layout : $"{layout}+{variant}";
    }

    private static bool IsIdentifier(string value) =>
        value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
