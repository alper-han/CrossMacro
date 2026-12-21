using System.Text.Json.Serialization;

namespace CrossMacro.Commands.Automation;

public sealed record TextExpansionData(
    string Trigger,
    string Replacement,
    bool IsEnabled,
    string Method,
    string InsertionMode,
    string DirectTypingMethod,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MacroFilePath = null);
