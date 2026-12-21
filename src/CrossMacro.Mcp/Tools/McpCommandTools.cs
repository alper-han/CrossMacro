using CrossMacro.Application.Profiles;
using CrossMacro.Commands.Automation;
using CrossMacro.Commands.Execution;
using CrossMacro.Mcp.Services.Operations;

namespace CrossMacro.Mcp.Tools;

public sealed class McpCommandTools(
    AutomationCommandService automation,
    McpOperationCoordinator operationCoordinator,
    ICommandLine commandLine,
    IProfileOperations profileOperations,
    McpToolAuthorization authorization,
    McpPathAuthorizer pathAuthorizer)
{
    private readonly AutomationCommandService _automation = automation;
    private readonly McpOperationCoordinator _operationCoordinator = operationCoordinator;
    private readonly ICommandLine _commandLine = commandLine;
    private readonly IProfileOperations _profileOperations = profileOperations;
    private readonly McpToolAuthorization _authorization = authorization;
    private readonly McpPathAuthorizer _pathAuthorizer = pathAuthorizer;

    [McpServerTool(Name = "command.execute", Title = "Execute a CrossMacro command", ReadOnly = false, Destructive = true, Idempotent = false, UseStructuredContent = true, OutputSchemaType = typeof(McpCommandExecuteResult))]
    [Description("Executes a restricted existing CrossMacro CLI command using a command token and argument array, never a shell command string.")]
    public async Task<CallToolResult> ExecuteCommandAsync(
        string command,
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var capability = _authorization.Require(McpCapability.CommandExecute);
        if (capability is not null)
        {
            return CreateCommandExecuteToolResult(capability, command.Trim(), operationStarted: false, operationId: null);
        }

        var commandArguments = arguments ?? [];
        var policyOutcome = McpCommandPolicy.Validate(command, commandArguments);
        if (!policyOutcome.Success)
        {
            return CreateCommandExecuteToolResult(policyOutcome, command.Trim(), operationStarted: false, operationId: null);
        }

        var normalizedCommand = command.Trim().ToLowerInvariant();
        var parseArguments = new string[commandArguments.Count + 1];
        parseArguments[0] = normalizedCommand;
        for (var index = 0; index < commandArguments.Count; index++)
        {
            parseArguments[index + 1] = commandArguments[index];
        }

        if (!_commandLine.TryParse(parseArguments, out var parsedOptions, out var parseError))
        {
            return CreateCommandExecuteToolResult(
                McpToolOutcomeMapper.InvalidArguments(parseError ?? "Command arguments are invalid."),
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        if (parsedOptions is McpOptions or HeadlessOptions or QuickSetupOptions)
        {
            return CreateCommandExecuteToolResult(
                McpToolOutcomeMapper.InvalidArguments("This command is not available through command.execute."),
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        var commandCapability = _authorization.RequireCommand(parsedOptions);
        if (commandCapability is not null)
        {
            return CreateCommandExecuteToolResult(
                commandCapability,
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        if (!_authorization.TryAuthorizeCommandOptions(parsedOptions, out var authorizedOptions, out var authorizationError))
        {
            return CreateCommandExecuteToolResult(
                authorizationError,
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        var taskAuthorization = await _authorization.TryAuthorizeParsedCommandTaskMacroAsync(authorizedOptions, cancellationToken).ConfigureAwait(false);
        if (taskAuthorization is not null)
        {
            return CreateCommandExecuteToolResult(
                taskAuthorization,
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        if (authorizedOptions is ProfileOptions profileOptions)
        {
            var profileResult = await _profileOperations.ExecuteAsync(
                McpProfileOperationMapper.ToRequest(profileOptions), cancellationToken).ConfigureAwait(false);
            return CreateCommandExecuteToolResult(
                McpProfileOperationMapper.ToOutcome(profileResult),
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }

        if (authorizedOptions is PlayOptions playOptions)
        {
            return await StartParsedPlayCommandAsync(playOptions, normalizedCommand, cancellationToken).ConfigureAwait(false);
        }

        if (authorizedOptions is RunOptions runOptions)
        {
            return await StartParsedRunCommandAsync(runOptions, normalizedCommand, cancellationToken).ConfigureAwait(false);
        }

        if (authorizedOptions is RecordOptions recordOptions)
        {
            return await StartParsedRecordCommandAsync(recordOptions, normalizedCommand, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await _authorization.RunWithTaskAuthorizationAsync(async () =>
            {
                var result = await _commandLine.ExecuteAsync(authorizedOptions, cancellationToken).ConfigureAwait(false);
                var outcome = McpToolOutcomeMapper.FromResultRedactingErrorDetails(result);
                if (outcome.Success && result.Data is TextExpansionTestData { Expansion.MacroFilePath: not null })
                {
                    // The CLI test message can contain a stored path outside the MCP read roots.
                    outcome = outcome with { Message = "Text expansion resolved." };
                }

                return CreateCommandExecuteToolResult(
                    outcome,
                    normalizedCommand,
                    operationStarted: false,
                    operationId: null);
            }, outcome => CreateCommandExecuteToolResult(outcome, normalizedCommand, operationStarted: false, operationId: null),
                requireInputAutomationForMacro: authorizedOptions is TextExpansionOptions).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return CreateCommandExecuteToolResult(
                McpToolOutcomeMapper.FromException(exception),
                normalizedCommand,
                operationStarted: false,
                operationId: null);
        }
    }

    private async Task<CallToolResult> StartParsedPlayCommandAsync(PlayOptions options, string command, CancellationToken cancellationToken)
    {
        if (!_pathAuthorizer.TryNormalizeMacroPath(options.MacroFilePath, out var normalizedMacroPath, out var pathError))
        {
            return CreateCommandExecuteToolResult(pathError, command, operationStarted: false, operationId: null);
        }

        if (!McpAutomationPolicy.TryFromCliTimeout(options.TimeoutSeconds, "timeoutSeconds", out var timeoutSeconds, out var timeoutError))
        {
            return CreateCommandExecuteToolResult(timeoutError, command, operationStarted: false, operationId: null);
        }

        options = options with { MacroFilePath = normalizedMacroPath, TimeoutSeconds = timeoutSeconds };
        var preflight = await _automation.PreflightAsync(options, cancellationToken).ConfigureAwait(false);
        if (!preflight.Success)
        {
            return CreateCommandExecuteToolResult(McpToolOutcomeMapper.FromPreflightResult(preflight), command, operationStarted: false, operationId: null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var start = _operationCoordinator.Start(
            McpAutomationOperationKind.Play,
            token => _automation.PlayBoundedAsync(options, token),
            CancellationToken.None);
        return CreateCommandExecuteToolResult(
            start.Error ?? McpToolOutcomeMapper.Success("Command operation started."),
            command,
            operationStarted: start.Started,
            operationId: start.Operation?.OperationId);
    }

    private async Task<CallToolResult> StartParsedRunCommandAsync(RunOptions options, string command, CancellationToken cancellationToken)
    {
        var normalizedStepFilePath = options.StepFilePath;
        if (options.StepFilePath is not null)
        {
            var fileReadCapability = _authorization.Require(McpCapability.FileRead);
            if (fileReadCapability is not null)
            {
                return CreateCommandExecuteToolResult(fileReadCapability, command, operationStarted: false, operationId: null);
            }

            if (!_pathAuthorizer.TryAuthorizeFileReadPath(options.StepFilePath, out normalizedStepFilePath, out var stepPathError))
            {
                return CreateCommandExecuteToolResult(stepPathError, command, operationStarted: false, operationId: null);
            }
        }

        if (options.StepFilePath is not null)
        {
            options = options with { StepFilePath = normalizedStepFilePath };

            var shellCapability = _authorization.Require(McpCapability.ShellExecute);
            if (shellCapability is not null)
            {
                return CreateCommandExecuteToolResult(shellCapability, command, operationStarted: false, operationId: null);
            }
        }

        if (!McpAutomationPolicy.TryFromCliTimeout(options.TimeoutSeconds, "timeoutSeconds", out var timeoutSeconds, out var timeoutError))
        {
            return CreateCommandExecuteToolResult(timeoutError, command, operationStarted: false, operationId: null);
        }

        options = options with { TimeoutSeconds = timeoutSeconds };

        var inlineShellCapability = _authorization.RequireShell(options.Steps);
        if (inlineShellCapability is not null)
        {
            return CreateCommandExecuteToolResult(inlineShellCapability, command, operationStarted: false, operationId: null);
        }

        if (options.ImageAssets is not null)
        {
            var fileReadCapability = _authorization.Require(McpCapability.FileRead);
            if (fileReadCapability is not null)
            {
                return CreateCommandExecuteToolResult(fileReadCapability, command, operationStarted: false, operationId: null);
            }

            var normalizedAssets = new List<RunImageAssetRequest>(options.ImageAssets.Count);
            foreach (var asset in options.ImageAssets)
            {
                if (!_pathAuthorizer.TryAuthorizeImageOrMacroReadPath(asset.FilePath, out var normalizedAssetPath, out var assetPathError))
                {
                    return CreateCommandExecuteToolResult(assetPathError, command, operationStarted: false, operationId: null);
                }

                normalizedAssets.Add(asset with { FilePath = normalizedAssetPath });
            }

            options = options with { ImageAssets = normalizedAssets };
        }

        var preflight = await _automation.PreflightAsync(options, cancellationToken).ConfigureAwait(false);
        if (!preflight.Success)
        {
            return CreateCommandExecuteToolResult(McpToolOutcomeMapper.FromPreflightResult(preflight), command, operationStarted: false, operationId: null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var start = _operationCoordinator.Start(
            McpAutomationOperationKind.Run,
            token => _automation.RunBoundedAsync(options, token),
            CancellationToken.None);
        return CreateCommandExecuteToolResult(
            start.Error ?? McpToolOutcomeMapper.Success("Command operation started."),
            command,
            operationStarted: start.Started,
            operationId: start.Operation?.OperationId);
    }

    private async Task<CallToolResult> StartParsedRecordCommandAsync(RecordOptions options, string command, CancellationToken cancellationToken)
    {
        if (!_pathAuthorizer.TryNormalizeRecordingOutputPath(options.OutputFilePath, out var normalizedOutputPath, out var pathError))
        {
            return CreateCommandExecuteToolResult(pathError, command, operationStarted: false, operationId: null);
        }

        if (!McpAutomationPolicy.TryFromCliTimeout(options.DurationSeconds, "durationSeconds", out var durationSeconds, out var durationError))
        {
            return CreateCommandExecuteToolResult(durationError, command, operationStarted: false, operationId: null);
        }

        options = options with { OutputFilePath = normalizedOutputPath, DurationSeconds = durationSeconds };
        var preflight = await _automation.PreflightAsync(options, cancellationToken).ConfigureAwait(false);
        if (!preflight.Success)
        {
            return CreateCommandExecuteToolResult(McpToolOutcomeMapper.FromPreflightResult(preflight), command, operationStarted: false, operationId: null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var start = _operationCoordinator.Start(
            McpAutomationOperationKind.Record,
            token => _automation.RecordBoundedAsync(options, token),
            CancellationToken.None);
        return CreateCommandExecuteToolResult(
            start.Error ?? McpToolOutcomeMapper.Success("Command operation started."),
            command,
            operationStarted: start.Started,
            operationId: start.Operation?.OperationId);
    }

    private static CallToolResult CreateCommandExecuteToolResult(
        McpToolOutcome outcome,
        string command,
        bool operationStarted,
        string? operationId) =>
        new()
        {
            Content = [new TextContentBlock { Text = outcome.Message }],
            StructuredContent = JsonSerializer.SerializeToElement(
                new McpCommandExecuteResult(outcome, command, operationStarted, operationId),
                McpJsonContext.Default.McpCommandExecuteResult),
            IsError = !outcome.Success,
        };
}
