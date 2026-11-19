using CrossMacro.Core.Services.Scripting;
using CrossMacro.Platform.Abstractions.ScreenCapture;

namespace CrossMacro.Infrastructure.Tests.Services.Playback;

/// <summary>A host policy (MCP) must hold every shell/clipboard/screenshot step of a played macro, whatever file it came from.</summary>
public sealed class ScriptEffectPolicyPlaybackTests
{
    [Fact]
    public async Task PlayAsync_WhenPolicyDeniesShell_FailsPlaybackWithoutRunningTheCommand()
    {
        var runner = Substitute.For<IShellCommandRunner>();
        using var player = CreatePlayer(new DenyingPolicy(), shellCommandRunner: runner);
        var macro = new MacroSequence { ScriptSteps = { "shell \"printf ok\"" } };

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = (await act.Should().ThrowAsync<ScriptEffectDeniedException>()).Which.Message.Should().Contain("shell");
        _ = runner.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task PlayAsync_WhenPolicyAllowsShell_RunsTheCommand()
    {
        var runner = Substitute.For<IShellCommandRunner>();
        _ = runner.RunAsync(Arg.Any<ShellCommandRequest>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(new ShellCommandResult(0, "", ""));
        using var player = CreatePlayer(new DenyingPolicy { AllowShell = true }, shellCommandRunner: runner);
        var macro = new MacroSequence { ScriptSteps = { "shell \"printf ok\"" } };

        await player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = runner.ReceivedCalls().Should().ContainSingle();
    }

    [Fact]
    public async Task PlayAsync_WhenPolicyDeniesClipboardCapture_PressesNoKeysAndReadsNoClipboard()
    {
        var activity = new List<string>();
        var clipboard = Substitute.For<IClipboardService>();
        _ = clipboard.IsSupported.Returns(returnThis: true);
        var keyCodeMapper = MacroPlayerTestFactory.CreateKeyCodeMapper();
        _ = keyCodeMapper.GetKeyCode("ctrl").Returns(29);
        _ = keyCodeMapper.GetKeyCode("c").Returns(46);
        _ = keyCodeMapper.IsModifierKeyCode(29).Returns(returnThis: true);
        using var player = CreatePlayer(
            new DenyingPolicy(),
            clipboardService: clipboard,
            inputSimulator: new ActivityRecordingInputSimulator(activity),
            keyCodeMapper: keyCodeMapper);
        var macro = new MacroSequence { ScriptSteps = { "clipboard capture ctrl+c selectedText" } };

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = await act.Should().ThrowAsync<ScriptEffectDeniedException>();
        _ = activity.Should().NotContain(entry => entry.StartsWith("input:key:", StringComparison.Ordinal));
        _ = clipboard.ReceivedCalls().Where(call => call.GetMethodInfo().Name is not "get_IsSupported").Should().BeEmpty();
    }

    [Theory]
    [InlineData("clipboard get value")]
    [InlineData("clipboard set hello")]
    public async Task PlayAsync_WhenPolicyDeniesClipboard_DoesNotTouchTheClipboard(string step)
    {
        var clipboard = Substitute.For<IClipboardService>();
        _ = clipboard.IsSupported.Returns(returnThis: true);
        using var player = CreatePlayer(new DenyingPolicy(), clipboardService: clipboard);
        var macro = new MacroSequence { ScriptSteps = { step } };

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = await act.Should().ThrowAsync<ScriptEffectDeniedException>();
        await clipboard.DidNotReceiveWithAnyArgs().GetTextAsync(TestContext.Current.CancellationToken);
        await clipboard.DidNotReceiveWithAnyArgs().SetTextAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PlayAsync_WhenPolicyDeniesScreenshotOutput_DoesNotCapture()
    {
        var screenshots = Substitute.For<IScreenshotCaptureService>();
        using var player = CreatePlayer(new DenyingPolicy(), screenshotCaptureService: screenshots);
        var macro = new MacroSequence { ScriptSteps = { "screenshot output \"/tmp/shot.png\"" } };

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = await act.Should().ThrowAsync<ScriptEffectDeniedException>();
        _ = screenshots.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task PlayAsync_WhenPolicyDeniesScreenshotToClipboard_DoesNotCapture()
    {
        var screenshots = Substitute.For<IScreenshotCaptureService>();
        using var player = CreatePlayer(new DenyingPolicy(), screenshotCaptureService: screenshots);
        var macro = new MacroSequence { ScriptSteps = { "screenshot clipboard" } };

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = await act.Should().ThrowAsync<ScriptEffectDeniedException>();
        _ = screenshots.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task PlayAsync_WhenPolicyRewritesScreenshotOutputPath_CapturesToTheNormalizedPath()
    {
        var screenshots = Substitute.For<IScreenshotCaptureService>();
        _ = screenshots.CaptureAsync(Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<ScreenRect?>(), Arg.Any<CancellationToken>())
            .Returns(ScreenshotCaptureResult.Ok(new ScreenshotCaptureData("/normalized/shot.png", 10, 20, "png", "fake", IsRegion: false, CopiedToClipboard: false)));
        using var player = CreatePlayer(new DenyingPolicy { AllowImageWrite = true }, screenshotCaptureService: screenshots);
        var macro = new MacroSequence { ScriptSteps = { "screenshot output \"/tmp/shot.png\"" } };

        await player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = await screenshots.Received(1).CaptureAsync("/normalized/shot.png", copyToClipboard: false, region: null, Arg.Any<CancellationToken>());
    }

    private static MacroPlayer CreatePlayer(
        IScriptEffectPolicy policy,
        IShellCommandRunner? shellCommandRunner = null,
        IClipboardService? clipboardService = null,
        IScreenshotCaptureService? screenshotCaptureService = null,
        IInputSimulator? inputSimulator = null,
        IKeyCodeMapper? keyCodeMapper = null)
    {
        keyCodeMapper ??= MacroPlayerTestFactory.CreateKeyCodeMapper();
        var positionProvider = Substitute.For<IMousePositionProvider>();
        _ = positionProvider.ProviderName.Returns("fake-position");
        _ = positionProvider.IsSupported.Returns(returnThis: true);

        return new MacroPlayer(
            new PlaybackValidator(keyCodeMapper, positionProvider),
            MacroPlayerTestFactory.CreateDependencies(
                positionProvider,
                keyCodeMapper,
                () => inputSimulator ?? Substitute.For<IInputSimulator>(),
                clipboardService: clipboardService,
                shellCommandRunner: shellCommandRunner,
                screenshotCaptureService: screenshotCaptureService,
                scriptEffectPolicy: policy));
    }

    /// <summary>Denies every effect unless it is explicitly allowed.</summary>
    private sealed class DenyingPolicy : IScriptEffectPolicy
    {
        public bool AllowShell { get; init; }

        public bool AllowImageWrite { get; init; }

        public void DemandShell()
        {
            if (!AllowShell)
            {
                throw new ScriptEffectDeniedException("denied shell");
            }
        }

        public void DemandClipboardRead() => throw new ScriptEffectDeniedException("denied clipboard read");

        public void DemandClipboardWrite() => throw new ScriptEffectDeniedException("denied clipboard write");

        public string DemandImageFileWrite(string path) =>
            AllowImageWrite ? "/normalized/shot.png" : throw new ScriptEffectDeniedException("denied image write");
    }
}
