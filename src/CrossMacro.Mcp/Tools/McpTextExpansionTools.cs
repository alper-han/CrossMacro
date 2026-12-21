using CrossMacro.Commands.Automation;
using CrossMacro.Core.Models.Automation.TextExpansion;

namespace CrossMacro.Mcp.Tools;

public sealed class McpTextExpansionTools(ITextExpansionCommandService textExpansionCommandService, McpToolAuthorization authorization)
{
    private readonly ITextExpansionCommandService _textExpansionCommandService = textExpansionCommandService;
    private readonly McpToolAuthorization _authorization = authorization;

    [McpServerTool(Name = "text_expansion.list", Title = "List text expansions", ReadOnly = true, Destructive = false, Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    public async Task<McpTextExpansionsResult> ListTextExpansionsAsync(string? profile = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync("list", McpCapability.TextExpansionRead, token => _textExpansionCommandService.ListAsync(profile, token), cancellationToken).ConfigureAwait(false);

    [McpServerTool(Name = "text_expansion.add", Title = "Add a text expansion", ReadOnly = false, Destructive = true, Idempotent = false, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    [Description("Provide exactly one of replacement (insert text) or macroPath (run an allowed absolute .macro file). Method and insertion options apply only to text.")]
    public async Task<McpTextExpansionsResult> AddTextExpansionAsync(
        string trigger,
        string? replacement = null,
        string? method = null,
        string? insertionMode = null,
        string? directTypingMethod = null,
        string? profile = null,
        string? macroPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var capability = macroPath is null
            ? _authorization.Require(McpCapability.TextExpansionWrite)
            : _authorization.RequireMacroExpansion();
        if (capability is not null)
        {
            return Create("add", capability);
        }

        if ((replacement is null) == (macroPath is null))
        {
            return Create("add", McpToolOutcomeMapper.InvalidArguments("Provide exactly one of replacement or macroPath."));
        }

        if (macroPath is not null)
        {
            if (method is not null || insertionMode is not null || directTypingMethod is not null)
            {
                return Create("add", McpToolOutcomeMapper.InvalidArguments("Text insertion options cannot be used with macroPath."));
            }

            if (!_authorization.TryNormalizeMacroPath(macroPath, out var normalizedPath, out var error))
            {
                return Create("add", error);
            }

            return await _authorization.RunWithTaskAuthorizationAsync(
                async () => Create("add", await _textExpansionCommandService.AddAsync(
                    trigger, string.Empty, PasteMethod.CtrlV, TextInsertionMode.Paste, DirectTypingMethod.FastBatch,
                    profile, cancellationToken, normalizedPath).ConfigureAwait(false)),
                outcome => Create("add", outcome),
                requireInputAutomationForMacro: true).ConfigureAwait(false);
        }

        if (!CommandValueTokens.TryParseDefinedEnum(method ?? nameof(PasteMethod.CtrlV), out PasteMethod pasteMethod)
            || !CommandValueTokens.TryParseDefinedEnum(insertionMode ?? nameof(TextInsertionMode.Paste), out TextInsertionMode insertion)
            || !CommandValueTokens.TryParseDefinedEnum(directTypingMethod ?? nameof(DirectTypingMethod.FastBatch), out DirectTypingMethod directTyping))
        {
            return Create("add", McpToolOutcomeMapper.InvalidArguments("Text expansion method options are invalid."));
        }

        var result = await _textExpansionCommandService.AddAsync(trigger, replacement!, pasteMethod, insertion, directTyping, profile, cancellationToken).ConfigureAwait(false);
        return Create("add", result);
    }

    [McpServerTool(Name = "text_expansion.remove", Title = "Remove a text expansion", ReadOnly = false, Destructive = true, Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    public async Task<McpTextExpansionsResult> RemoveTextExpansionAsync(string trigger, string? profile = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync("remove", McpCapability.TextExpansionWrite, token => _textExpansionCommandService.RemoveAsync(trigger, profile, token), cancellationToken).ConfigureAwait(false);

    [McpServerTool(Name = "text_expansion.enable", Title = "Enable a text expansion", ReadOnly = false, Destructive = true, Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    public Task<McpTextExpansionsResult> EnableTextExpansionAsync(string trigger, string? profile = null, CancellationToken cancellationToken = default) =>
        _authorization.RunWithTaskAuthorizationAsync(
            () => ExecuteAsync("enable", McpCapability.TextExpansionWrite, token => _textExpansionCommandService.EnableAsync(trigger, profile, token), cancellationToken),
            outcome => Create("enable", outcome),
            requireInputAutomationForMacro: true);

    [McpServerTool(Name = "text_expansion.disable", Title = "Disable a text expansion", ReadOnly = false, Destructive = true, Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    public async Task<McpTextExpansionsResult> DisableTextExpansionAsync(string trigger, string? profile = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync("disable", McpCapability.TextExpansionWrite, token => _textExpansionCommandService.DisableAsync(trigger, profile, token), cancellationToken).ConfigureAwait(false);

    [McpServerTool(Name = "text_expansion.test", Title = "Test a text expansion", ReadOnly = true, Destructive = false, Idempotent = true, UseStructuredContent = true, OutputSchemaType = typeof(McpTextExpansionsResult))]
    public async Task<McpTextExpansionsResult> TestTextExpansionAsync(string trigger, string? profile = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync("test", McpCapability.TextExpansionRead, token => _textExpansionCommandService.TestAsync(trigger, profile, token), cancellationToken).ConfigureAwait(false);

    private async Task<McpTextExpansionsResult> ExecuteAsync(string action, McpCapability requiredCapability, Func<CancellationToken, Task<OperationResult>> executeAsync, CancellationToken cancellationToken)
    {
        var capability = _authorization.Require(requiredCapability);
        if (capability is not null)
        {
            return Create(action, capability);
        }

        return Create(action, await executeAsync(cancellationToken).ConfigureAwait(false));
    }

    private static McpTextExpansionsResult Create(string action, McpToolOutcome outcome) =>
        new(action, outcome, [], ProfileId: null, Found: false);

    private McpTextExpansionsResult Create(string action, OperationResult result)
    {
        var expansions = new List<McpTextExpansion>();
        string? profileId = null;
        var found = false;
        if (result.Data is TextExpansionListData list)
        {
            profileId = list.ProfileId;
            expansions.AddRange(list.Expansions.Select(ToTextExpansion));
        }
        else if (result.Data is TextExpansionData expansion)
        {
            found = true;
            expansions.Add(ToTextExpansion(expansion));
        }
        else if (result.Data is TextExpansionTestData test)
        {
            found = test.Found;
            if (test.Expansion is not null)
            {
                expansions.Add(ToTextExpansion(test.Expansion));
            }
        }

        var outcome = McpToolOutcomeMapper.FromResultRedactingErrorDetails(result);
        if (result.Data is TextExpansionTestData { Found: true } && outcome.Success)
        {
            outcome = outcome with { Message = "Text expansion resolved." };
        }

        return new(action, outcome, expansions, profileId, found);
    }

    private McpTextExpansion ToTextExpansion(TextExpansionData expansion) =>
        new(expansion.Trigger, expansion.Replacement, expansion.IsEnabled, expansion.Method, expansion.InsertionMode,
            expansion.DirectTypingMethod, _authorization.VisibleMacroPath(expansion.MacroFilePath));
}
