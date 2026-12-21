using System.Text.Json.Serialization;

namespace CrossMacro.Mcp.Contracts.Tasks;

public sealed record McpTextExpansion(
    string Trigger,
    string Replacement,
    bool IsEnabled,
    string Method,
    string InsertionMode,
    string DirectTypingMethod,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MacroFilePath = null);
