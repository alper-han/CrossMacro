using CrossMacro.Cli.Commands;
using CrossMacro.Commands.Execution;
using CrossMacro.Core.Models.Macros;
using CrossMacro.Core.Services.Automation.Scheduling;
using CrossMacro.Core.Services.Automation.Shortcuts;
using CrossMacro.Core.Services.Clipboard;
using CrossMacro.Core.Services.Macros;
using CrossMacro.Core.Services.Playback;
using CrossMacro.Infrastructure.Services.Automation.Scheduling;
using CrossMacro.Infrastructure.Services.Automation.Shortcuts;
using CrossMacro.Infrastructure.Services.Playback;
using CrossMacro.Infrastructure.Services.ScreenReading;
using CrossMacro.Infrastructure.Services.Scripting;
using CrossMacro.Infrastructure.Services.Shell;
using CrossMacro.Platform.Abstractions.Input.Hotkeys;
using CrossMacro.Platform.Abstractions.Input.Keyboard;
using CrossMacro.Platform.Abstractions.WindowManagement;
using NSubstitute;

namespace CrossMacro.Mcp.Tests;

public sealed class McpScriptDenialTests : IDisposable
{
    private readonly TempDirectory _root = new();
    private readonly IMacroFileManager _files = Substitute.For<IMacroFileManager>();
    private readonly IKeyCodeMapper _keys = Substitute.For<IKeyCodeMapper>();
    private readonly McpCapabilityPolicy _capabilities;
    private readonly McpPathPolicy _paths;
    private readonly McpScriptEffectPolicy _effects;

    public McpScriptDenialTests()
    {
        var settings = new AppSettings();
        settings.McpSecurity.AllowCommandExecute = true;
        settings.McpSecurity.AllowTaskManage = true;
        settings.McpSecurity.AllowClipboardWrite = false;
        settings.McpSecurity.AllowShellExecute = false;
        settings.McpSecurity.AllowFileWrite = true;
        settings.McpSecurity.Paths = settings.McpSecurity.Paths.WithRoots(McpPathSetting.MacroRead, [_root.Path]);
        var service = new TestSettingsService(settings);
        _capabilities = new McpCapabilityPolicy(service);
        _paths = new McpPathPolicy(service);
        _effects = new McpScriptEffectPolicy(_capabilities, new McpPathAuthorizer(_paths));
        _effects.EnforceForSession();
    }

    public void Dispose() => _root.Dispose();

    [Theory]
    [InlineData("play", false, "shell \"printf secret\"", "capability_denied")]
    [InlineData("play", true, "screenshot output secret.png", "path_not_allowed")]
    [InlineData("run", true, "clipboard set secret", "capability_denied")]
    [InlineData("run", false, "screenshot output secret.png", "path_not_allowed")]
    public async Task Automation_DeniedStepFailsWithRedactedOutcome(string kind, bool commandBridge, string step, string code)
    {
        using var coordinator = new McpOperationCoordinator();
        var play = new MacroExecutionService(_files, CreatePlayer, new PlaybackValidator(_keys));
        var run = new RunScriptExecutionService(new RunScriptRuntimeService(CreatePlayer, _keys));
        var tools = McpToolTestFactory.CreateAutomationTools(play, coordinator, run, capabilityPolicy: _capabilities, pathPolicy: _paths);
        var path = kind is "play" ? StoreMacro(step) : null;
        var token = TestContext.Current.CancellationToken;

        CallToolResult started;
        if (commandBridge)
        {
            var commandTools = McpToolTestFactory.CreateCommandTools(play, coordinator, run, capabilityPolicy: _capabilities, pathPolicy: _paths);
            started = await commandTools.ExecuteCommandAsync(kind, path is null ? ["--step", step] : [path], token);
        }
        else
        {
            started = await tools.StartAutomationAsync(kind, macroPath: path, steps: path is null ? [step] : null, cancellationToken: token);
        }

        Assert.NotEqual(true, started.IsError);
        var start = Assert.IsType<JsonElement>(started.StructuredContent);
        var id = Assert.IsType<string>((commandBridge ? start : start.GetProperty("operation")).GetProperty("operationId").GetString());
        var completed = await McpTestData.WaitForAutomationCompletionAsync(tools, coordinator, id);
        var operation = completed.GetProperty("operation");
        Assert.Equal("failed", operation.GetProperty("state").GetString());
        AssertDenied(operation.GetProperty("outcome"), code);
        Assert.DoesNotContain("secret", completed.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScheduleRun_DeniedShellDoesNotReportSuccessfulTaskOrReturnItsPath()
    {
        var task = new ScheduledTask { MacroFilePath = StoreMacro("shell \"printf secret\""), IntervalValue = 5 };
        var repository = Substitute.For<IScheduledTaskRepository>();
        _ = repository.LoadAsync().Returns(Task.FromResult<IReadOnlyList<ScheduledTask>>([task]));
        var executor = new MacroScheduledTaskExecutor(_files, CreatePlayer, TimeProvider.System);
        using var scheduler = new SchedulerService(repository, executor, TimeProvider.System);
        using var manage = new ManageRunnableAutomationTasks<ScheduledTask>(ScheduleTaskKind.Instance, scheduler, scheduler.RunTaskAsync);
        var tools = McpToolTestFactory.CreateTaskTools(TaskCommandTestFactory.Schedule(manage), capabilityPolicy: _capabilities, pathPolicy: _paths);

        var result = await tools.RunScheduleAsync(task.Id.ToString(), TestContext.Current.CancellationToken);

        Assert.False(result.Outcome.Success);
        Assert.Equal("capability_denied", Assert.Single(result.Outcome.Errors).Code);
        Assert.Null(result.Run);
        Assert.Null(result.Task);
        Assert.Empty(result.Tasks);
    }

    [Fact]
    public async Task CommandExecute_StoredShortcutReportsDeniedScreenshotPathWithoutReturningIt()
    {
        var step = $"screenshot output \"{_root.Combine("secret.png")}\"";
        var task = new ShortcutTask { MacroFilePath = StoreMacro(step), Hotkeys = { "Ctrl+A" } };
        var repository = Substitute.For<IShortcutTaskRepository>();
        _ = repository.LoadAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<ShortcutTask>?>([task]));
        await using var hotkeys = Substitute.For<IGlobalHotkeyService>();
        using var shortcuts = new ShortcutService(_files, CreatePlayer, hotkeys, repository);
        using var manage = new ManageRunnableAutomationTasks<ShortcutTask>(ShortcutTaskKind.Instance, shortcuts, shortcuts.RunTaskAsync);
        var commands = TaskCommandTestFactory.Shortcut(manage);
        using var coordinator = new McpOperationCoordinator();
        var tools = McpToolTestFactory.CreateCommandTools(operationCoordinator: coordinator, shortcutCommands: commands,
            commandLine: McpToolTestFactory.CreateCommandLine(new TestCliCommandHandlerResolver(TaskCommandHandlers.ShortcutRun(commands))),
            capabilityPolicy: _capabilities, pathPolicy: _paths);

        var result = await tools.ExecuteCommandAsync("shortcut", ["run", task.Id.ToString()], TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        var content = Assert.IsType<JsonElement>(result.StructuredContent);
        AssertDenied(content.GetProperty("outcome"), "path_not_allowed");
        Assert.DoesNotContain("secret", content.GetRawText(), StringComparison.Ordinal);
        _ = await _files.Received(1).LoadAsync(task.MacroFilePath);
    }

    private static void AssertDenied(JsonElement outcome, string code)
    {
        Assert.False(outcome.GetProperty("success").GetBoolean());
        Assert.Equal((int)ExecutionOutcomeCode.EnvironmentError, outcome.GetProperty("exitCode").GetInt32());
        Assert.Equal(code, Assert.Single(outcome.GetProperty("errors").EnumerateArray()).GetProperty("code").GetString());
        Assert.Empty(outcome.GetProperty("warnings").EnumerateArray());
    }

    private string StoreMacro(string step)
    {
        var path = _root.WriteFile("secret.macro");
        _ = _files.LoadAsync(path).Returns(new MacroSequence { ScriptSteps = { step } });
        return path;
    }

    private MacroPlayer CreatePlayer()
    {
        var clipboard = Substitute.For<IClipboardService>();
        _ = clipboard.IsSupported.Returns(returnThis: true);
        return new MacroPlayer(new PlaybackValidator(_keys), new MacroPlayerDependencies(
            positionProvider: null, Substitute.For<IPlaybackTimingService>(), Task.Delay, static () => static () => 0d,
            inputSimulatorFactory: null, simulatorPool: null, Substitute.For<IScreenImageSearchReader>(), _keys, new NullWindowManager(), clipboard,
            Substitute.For<IShellCommandRunner>(), new TestScreenshotCaptureService(),
            Substitute.For<IImageClickMovementResolver>(), new TestImageAssetCodec(), _effects));
    }
}
