namespace CrossMacro.Infrastructure.Tests.Services.Macros;

/// <summary>
/// A macro file with shell steps runs them only when CrossMacro saved that script on this computer (or the
/// file predates the trust record); everything else is refused before any input or command is sent.
/// </summary>
public sealed class MacroScriptTrustTests : IDisposable
{
    private const string ShellStep = "shell \"printf ok\"";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("crossmacro-script-trust-");
    // The record is created "yesterday", so a file written by a test now is newer than it and not migrated.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow.AddDays(-1));
    private readonly MacroScriptTrustStore _store;
    private readonly MacroFileManager _manager;

    public MacroScriptTrustTests()
    {
        _store = new MacroScriptTrustStore(Path.Combine(_directory.FullName, "config"), _clock);
        _manager = CreateManager(_store);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task Load_WhenFileHasShellStepsAndWasNotSavedHere_IsUntrusted()
    {
        var path = WriteMacroFile("downloaded.macro", ShellStep);

        var loaded = await _manager.LoadAsync(path);

        _ = loaded!.IsScriptTrusted.Should().BeFalse();
        _ = loaded.ScriptSteps.Should().Equal(ShellStep);
    }

    [Fact]
    public async Task Load_WhenFileHasNoShellSteps_IsTrustedWithoutBeingRecorded()
    {
        var path = WriteMacroFile("plain.macro", "delay 5");

        var loaded = await _manager.LoadAsync(path);

        _ = loaded!.IsScriptTrusted.Should().BeTrue();
        _store.EnsureInitialized();
        _ = File.ReadAllText(_store.FilePath).Should().Contain("\"entries\": []");
    }

    [Fact]
    public async Task Save_GrantsTrustToTheSavedScript_ByContentRatherThanPath()
    {
        var path = Path.Combine(_directory.FullName, "mine.macro");
        await _manager.SaveAsync(CreateMacro(ShellStep), path);
        var copy = Path.Combine(_directory.FullName, "copy.macro");
        File.Copy(path, copy);

        _ = (await _manager.LoadAsync(path))!.IsScriptTrusted.Should().BeTrue();
        _ = (await _manager.LoadAsync(copy))!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenTheTrustRecordCannotBeWritten_KeepsTheFileButItStaysUntrustedUntilARetrySucceeds()
    {
        var blocker = Path.Combine(_directory.FullName, "blocked-config");
        File.WriteAllText(blocker, "a file where the config directory should be");
        var manager = CreateManager(new MacroScriptTrustStore(blocker, _clock));
        var path = Path.Combine(_directory.FullName, "mine.macro");

        var failed = await manager.SaveAsync(CreateMacro(ShellStep), path);

        _ = failed.ScriptTrustNotRecorded.Should().BeTrue();
        _ = File.Exists(path).Should().BeTrue();
        _ = (await manager.LoadAsync(path))!.IsScriptTrusted.Should().BeFalse();

        File.Delete(blocker);
        var retried = await manager.SaveAsync(CreateMacro(ShellStep), path);

        _ = retried.ScriptTrustNotRecorded.Should().BeFalse();
        _ = (await manager.LoadAsync(path))!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenTheTrustRecordCannotBeWrittenButNothingNeedsTrust_IsAPlainSuccess()
    {
        var blocker = Path.Combine(_directory.FullName, "blocked-config");
        File.WriteAllText(blocker, "a file where the config directory should be");
        var manager = CreateManager(new MacroScriptTrustStore(blocker, _clock));
        var path = Path.Combine(_directory.FullName, "plain.macro");

        var result = await manager.SaveAsync(CreateMacro("delay 5"), path);

        _ = result.ScriptTrustNotRecorded.Should().BeFalse();
        _ = (await manager.LoadAsync(path))!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task Load_WhenTheSavedScriptWasEditedOutsideCrossMacro_IsUntrustedAgain()
    {
        var path = Path.Combine(_directory.FullName, "mine.macro");
        await _manager.SaveAsync(CreateMacro(ShellStep), path);
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(path, text.Replace("printf ok", "rm -rf ~", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var loaded = await _manager.LoadAsync(path);

        _ = loaded!.ScriptSteps.Should().ContainSingle().Which.Should().Contain("rm -rf");
        _ = loaded.IsScriptTrusted.Should().BeFalse();
    }

    [Fact]
    public async Task Load_WhenOnlyEventsOrNameChange_KeepsTrust()
    {
        var path = Path.Combine(_directory.FullName, "mine.macro");
        await _manager.SaveAsync(CreateMacro(ShellStep), path);
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(path, text.Replace("# Name: Trust Test", "# Name: Renamed", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var loaded = await _manager.LoadAsync(path);
        _ = loaded!.Name.Should().Be("Renamed");
        _ = loaded.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task SaveLoad_RoundTripsTheFingerprintOfAwkwardSteps()
    {
        var path = Path.Combine(_directory.FullName, "awkward.macro");
        var macro = CreateMacro(ShellStep + "   ", "", "delay 5", "shell \"printf a\nprintf b\"");

        await _manager.SaveAsync(macro, path);

        _ = (await _manager.LoadAsync(path))!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenTheMacroCameFromAnUntrustedFile_DoesNotGrantTrust()
    {
        var downloaded = WriteMacroFile("downloaded.macro", ShellStep);
        var loaded = (await _manager.LoadAsync(downloaded))!;
        var resaved = Path.Combine(_directory.FullName, "resaved.macro");

        await _manager.SaveAsync(loaded, resaved);
        await _manager.SaveAsync(loaded.Clone(), resaved);

        _ = (await _manager.LoadAsync(resaved))!.IsScriptTrusted.Should().BeFalse();
        _ = (await _manager.LoadAsync(downloaded))!.IsScriptTrusted.Should().BeFalse();
    }

    [Fact]
    public async Task Save_WhenAnEditorBuiltsANewMacroFromTheSameScript_GrantsTrust()
    {
        var downloaded = WriteMacroFile("downloaded.macro", ShellStep);
        var loaded = (await _manager.LoadAsync(downloaded))!;
        var rebuilt = CreateMacro(loaded.ScriptSteps.ToArray());

        await _manager.SaveAsync(rebuilt, downloaded);

        _ = (await _manager.LoadAsync(downloaded))!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task Load_WhenTheFileIsOlderThanTheTrustRecord_IsMigratedAsTrusted()
    {
        var path = WriteMacroFile("legacy.macro", ShellStep);
        var futureClock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddHours(1));
        var store = new MacroScriptTrustStore(Path.Combine(_directory.FullName, "fresh-config"), futureClock);
        store.EnsureInitialized();

        var loaded = await CreateManager(store).LoadAsync(path);

        _ = loaded!.IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public void Clone_PreservesScriptTrust()
    {
        var untrusted = CreateMacro(ShellStep);
        untrusted.IsScriptTrusted = false;

        _ = untrusted.Clone().IsScriptTrusted.Should().BeFalse();
        _ = CreateMacro(ShellStep).Clone().IsScriptTrusted.Should().BeTrue();
    }

    [Fact]
    public async Task PlayAsync_WhenFileMacroIsUntrusted_FailsBeforeAnyCommandOrInput()
    {
        var path = WriteMacroFile("downloaded.macro", "delay 5", ShellStep);
        var macro = (await _manager.LoadAsync(path))!;
        var runner = Substitute.For<IShellCommandRunner>();
        var simulatorCreated = false;
        var simulator = Substitute.For<IInputSimulator>();
        using var player = CreatePlayer(runner, () =>
        {
            simulatorCreated = true;
            return simulator;
        });

        var act = () => player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain(PlaybackValidator.UntrustedShellScriptMessage);
        _ = runner.ReceivedCalls().Should().BeEmpty();
        _ = simulator.ReceivedCalls().Should().BeEmpty();
        _ = simulatorCreated.Should().BeFalse();
    }

    [Fact]
    public async Task PlayAsync_WhenFileMacroWasSavedHere_RunsTheShellStep()
    {
        var path = Path.Combine(_directory.FullName, "mine.macro");
        await _manager.SaveAsync(CreateMacro(ShellStep), path);
        var macro = (await _manager.LoadAsync(path))!;
        var runner = Substitute.For<IShellCommandRunner>();
        _ = runner.RunAsync(Arg.Any<ShellCommandRequest>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(new ShellCommandResult(0, "", ""));
        using var player = CreatePlayer(runner);

        await player.PlayAsync(macro, cancellationToken: TestContext.Current.CancellationToken);

        _ = runner.ReceivedCalls().Should().ContainSingle();
    }

    [Fact]
    public async Task PlayAsync_WhenMacroWasBuiltInMemory_RunsTheShellStepWithoutAnyRecord()
    {
        var runner = Substitute.For<IShellCommandRunner>();
        _ = runner.RunAsync(Arg.Any<ShellCommandRequest>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(new ShellCommandResult(0, "", ""));
        using var player = CreatePlayer(runner);

        await player.PlayAsync(CreateMacro(ShellStep), cancellationToken: TestContext.Current.CancellationToken);

        _ = runner.ReceivedCalls().Should().ContainSingle();
    }

    [Fact]
    public void Validate_WhenUntrustedMacroHasNoShellSteps_IsStillValid()
    {
        var macro = CreateMacro("delay 5");
        macro.IsScriptTrusted = false;

        var result = new PlaybackValidator(MacroPlayerTestFactory.CreateKeyCodeMapper()).Validate(macro);

        _ = result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_WhenUntrustedMacroHasShellSteps_ReportsOnlyTheTrustError()
    {
        var macro = CreateMacro("delay 5", ShellStep);
        macro.IsScriptTrusted = false;

        var result = new PlaybackValidator(MacroPlayerTestFactory.CreateKeyCodeMapper()).Validate(macro);

        _ = result.Errors.Should().Equal(PlaybackValidator.UntrustedShellScriptMessage);
    }

    /// <summary>Schedules, shortcuts, triggers, the GUI and the CLI all play through <see cref="MacroPlayer"/>.</summary>
    [Fact]
    public async Task ScheduledTask_WhenMacroFileIsUntrusted_FailsWithoutRunningTheCommand()
    {
        var path = WriteMacroFile("downloaded.macro", ShellStep);
        var runner = Substitute.For<IShellCommandRunner>();
        var executor = new MacroScheduledTaskExecutor(_manager, () => CreatePlayer(runner), _clock);
        var task = new ScheduledTask { MacroFilePath = path, Type = ScheduleType.SpecificTime, IsEnabled = true };

        await executor.ExecuteAsync(task, TestContext.Current.CancellationToken);

        _ = task.LastStatus.Should().StartWith("Error: Playback validation failed").And.Contain("not saved on this computer");
        _ = runner.ReceivedCalls().Should().BeEmpty();
    }

    private string WriteMacroFile(string name, params string[] scriptSteps)
    {
        var path = Path.Combine(_directory.FullName, name);
        var text = "# Name: Hand Written\n# Format: CrossMacroFormatV4\n[Script]\n"
            + string.Concat(scriptSteps.Select(static step => step + "\n"))
            + "[Events]\n";
        File.WriteAllText(path, text);
        return path;
    }

    private static MacroSequence CreateMacro(params string[] scriptSteps)
    {
        var macro = new MacroSequence { Name = "Trust Test" };
        foreach (var step in scriptSteps)
        {
            macro.ScriptSteps.Add(step);
        }

        return macro;
    }

    private static MacroFileManager CreateManager(MacroScriptTrustStore store) =>
        new(() => MacroPlayerTestFactory.CreateKeyCodeMapper(), scriptTrustStore: store);

    private static MacroPlayer CreatePlayer(IShellCommandRunner runner, Func<IInputSimulator>? inputSimulatorFactory = null)
    {
        var keyCodeMapper = MacroPlayerTestFactory.CreateKeyCodeMapper();
        var positionProvider = Substitute.For<IMousePositionProvider>();
        _ = positionProvider.ProviderName.Returns("fake-position");
        _ = positionProvider.IsSupported.Returns(returnThis: true);

        return new MacroPlayer(
            new PlaybackValidator(keyCodeMapper, positionProvider),
            MacroPlayerTestFactory.CreateDependencies(
                positionProvider,
                keyCodeMapper,
                inputSimulatorFactory ?? (() => Substitute.For<IInputSimulator>()),
                shellCommandRunner: runner));
    }
}
