namespace CrossMacro.Mcp.Contracts.Tasks;

public sealed class McpShortcutTaskRun
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public IReadOnlyList<string> Hotkeys { get; init; } = [];
    public string MacroFilePath { get; init; } = string.Empty;
    public bool RunOnPressAndRelease { get; init; }
    public bool RunOnRelease { get; init; }
    public string ReleaseMacroFilePath { get; init; } = string.Empty;
    public DateTime? LastTriggeredTime { get; init; }
    public string? LastStatus { get; init; }
}
