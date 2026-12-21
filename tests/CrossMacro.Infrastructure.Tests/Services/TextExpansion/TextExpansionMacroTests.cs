namespace CrossMacro.Infrastructure.Tests.Services.TextExpansion;

public sealed class TextExpansionMacroTests
{
    [Fact]
    public async Task TypingHotstring_ErasesTriggerBeforePlayingStoredMacroOnce()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory();
        var path = directory.Combine("greeting.macro");
        var mapper = MacroPlayerTestFactory.CreateKeyCodeMapper();
        _ = mapper.GetKeyName(28).Returns("ENTER");
        var files = new MacroFileManager(() => mapper);
        _ = await files.SaveAsync(new MacroSequence
        {
            Name = "greeting",
            IsAbsoluteCoordinates = false,
            Events =
            {
                new() { Type = EventType.KeyPress, KeyCode = 28 },
                new() { Type = EventType.KeyRelease, KeyCode = 28 },
            },
        }, path);
        using var store = new ProfileTextExpansionStore();
        await store.SaveAsync(directory.Path, [new() { Trigger = ",hi", MacroFilePath = path }], token);
        using var storage = new TextExpansionStorageService(directory.Path, store);
        _ = await storage.LoadAsync();

        var output = new List<(int Code, bool Down)>();
        IInputSimulator CreateSimulator()
        {
            var simulator = Substitute.For<IInputSimulator>();
            _ = simulator.IsSupported.Returns(returnThis: true);
            simulator.When(s => s.KeyPress(Arg.Any<int>(), Arg.Any<bool>())).Do(call =>
                output.Add((call.ArgAt<int>(0), call.ArgAt<bool>(1))));
            return simulator;
        }
        var layout = Substitute.For<IKeyboardLayoutService>();
        var clipboard = Substitute.For<IClipboardService>();
        var settings = SettingsServiceSubstitute.Create();
        _ = settings.Current.Returns(new AppSettings { EnableTextExpansion = true });
        var capture = Substitute.For<IInputCapture>();
        await using var executor = new TextExpansionExecutor(clipboard, layout, CreateSimulator, new PacedTimeProvider(),
            files, () => new MacroPlayer(new PlaybackValidator(mapper, provider: null),
                MacroPlayerTestFactory.CreateDependencies(positionProvider: null, mapper, CreateSimulator)));
        var clock = new FakeTimeProvider();
        using var service = new TextExpansionService(settings, storage, () => capture, new InputProcessor(layout), new TextBufferState(), executor, clock);
        service.Start();
        foreach (var (code, character) in new[] { (51, ','), (35, 'h'), (23, 'i') })
        {
            _ = layout.GetCharFromKeyCode(code, leftShift: false, rightShift: false, rightAlt: false,
                leftAlt: false, leftCtrl: false, capsLock: false).Returns(character);
            foreach (var value in new[] { 1, 0 })
            {
                capture.InputReceived += Raise.Event<EventHandler<CapturedInputEventArgs>>(this,
                    new CapturedInputEventArgs { Type = InputEventType.Key, Code = code, Value = value });
            }
        }
        var expansion = service.ExpansionTask;
        Assert.NotNull(expansion);
        clock.Advance(TextExpansionExecutionTimings.DirectTypingInterElementDelay);
        await expansion.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, token);
        const int backspace = InputEventCode.KEY_BACKSPACE;
        _ = output.Should().Equal((backspace, true), (backspace, false), (backspace, true), (backspace, false),
            (backspace, true), (backspace, false), (28, true), (28, false));
        Assert.Empty(clipboard.ReceivedCalls());
    }

    [Fact]
    public async Task MissingMacro_LeavesTypedTriggerIntact()
    {
        var simulator = Substitute.For<IInputSimulator>();
        var files = new MacroFileManager(MacroPlayerTestFactory.CreateKeyCodeMapper);
        await using var executor = new TextExpansionExecutor(Substitute.For<IClipboardService>(), Substitute.For<IKeyboardLayoutService>(),
            () => simulator, new PacedTimeProvider(), files, () => throw new InvalidOperationException());
        var entry = new TextExpansionEntry { Trigger = ",hi", MacroFilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.macro") };
        _ = await Assert.ThrowsAsync<FileNotFoundException>(() => executor.ExpandAsync(entry, TestContext.Current.CancellationToken));
        simulator.DidNotReceive().KeyPress(Arg.Any<int>(), Arg.Any<bool>());
    }
}
