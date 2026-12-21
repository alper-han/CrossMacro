
namespace CrossMacro.Infrastructure.Tests.Services.Automation.Shortcuts;

public sealed class ShortcutServiceTests : IDisposable
{
    private readonly IMacroFileManager _fileManager;
    private readonly Func<IMacroPlayer> _playerFactory;
    private readonly IMacroPlayer _player;
    private readonly IGlobalHotkeyService _hotkeyService;
    private readonly IWindowManager _windowManager;
    private readonly ShortcutService _service;
    private readonly string _testRootDirectory;
    private readonly string _shortcutsFilePath;

    public ShortcutServiceTests()
    {
        _testRootDirectory = Path.Combine(
            Path.GetTempPath(),
            "crossmacro-tests",
            nameof(ShortcutServiceTests),
            Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_testRootDirectory);
        _shortcutsFilePath = Path.Combine(_testRootDirectory, "shortcuts.json");

        _fileManager = Substitute.For<IMacroFileManager>();
        _player = Substitute.For<IMacroPlayer>();
        _playerFactory = () => _player;
        _hotkeyService = Substitute.For<IGlobalHotkeyService>();
        _windowManager = Substitute.For<IWindowManager>();

        _service = new ShortcutService(_fileManager, _playerFactory, _hotkeyService, CreateRepository(), windowManager: _windowManager);
    }

    private JsonShortcutTaskRepository CreateRepository() => new(_shortcutsFilePath, CreateNormalizer());

    private static IShortcutHotkeyNormalizer CreateNormalizer()
    {
        var layoutService = Substitute.For<IKeyboardLayoutService>();
        layoutService.GetKeyCode(Arg.Any<string>()).Returns(-1);
        layoutService.GetKeyName(30).Returns("A");
        layoutService.GetKeyName(50).Returns("M");
        layoutService.GetKeyName(57).Returns("Space");
        layoutService.GetKeyName(63).Returns("F5");
        layoutService.GetKeyName(64).Returns("F6");
        layoutService.GetKeyName(67).Returns("F9");
        var keyCodeMapper = new KeyCodeMapper(layoutService);
        return new ShortcutHotkeyNormalizer(
            keyCodeMapper,
            new HotkeyStringBuilder(keyCodeMapper));
    }

    public void Dispose()
    {
        _service.Dispose();

        try
        {
            if (Directory.Exists(_testRootDirectory))
            {
                Directory.Delete(_testRootDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort test cleanup tolerates expected filesystem failures.
        }
    }

    [Fact]
    public void Start_SubscribesToHotkeyService()
    {
        _service.Start();

        // We can verify this by checking if IsListening is true, 
        // verifying event subscription is hard with NSubstitute unless we inspect calls to add_Event.
        // But implementation sets IsListening.
        _ = _service.IsListening.Should().BeTrue();
    }

    [Fact]
    public void Stop_UnsubscribesAndSetsListeningFalse()
    {
        _service.Start();
        _service.StopShortcuts();

        _ = _service.IsListening.Should().BeFalse();
    }

    [Fact]
    public async Task OnRawInputReceived_ExecutesMatchingTask()
    {
        var task = new ShortcutTask
        {
            Name = "Test",
            MacroFilePath = "test.macro",
            Hotkeys = { "F5" },
            PlaybackSpeed = 0.0,
            IsEnabled = true,
        };
        _service.Tasks.Add(task);

        _ = _fileManager.LoadAsync(Arg.Any<string>())
            .Returns(Task.FromResult<MacroSequence?>(new MacroSequence { Events = { new MacroEvent() } }));
        _ = _player
            .PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var executed = new TaskCompletionSource<ShortcutExecutedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executionSignaled = 0;
        _service.ShortcutExecuted += (_, e) =>
        {
            if (e.Task.Id == task.Id && Interlocked.Exchange(ref executionSignaled, 1) is 0)
            {
                executed.SetResult(e);
            }
        };

        _service.Start();

        var tempFile = Path.GetTempFileName();
        task.MacroFilePath = tempFile;

        try
        {
            _hotkeyService.RawInputReceived += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
                this,
                new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));
            var result = await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

            _ = result.Success.Should().BeTrue();
            await _player.Received(1).PlayAsync(
                Arg.Any<MacroSequence>(),
                Arg.Is<PlaybackOptions>(o => double.Equals(o.SpeedMultiplier, PlaybackOptions.MinSpeedMultiplier)),
                Arg.Any<CancellationToken>());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task AliasHotkeys_ResolveToOneTaskToggleState_AndKeepExactModifiersDistinct()
    {
        var clock = new FakeTimeProvider();
        using var service = new ShortcutService(
            _fileManager, _playerFactory, _hotkeyService,
            timeProvider: clock, taskRepository: CreateRepository());
        var macroPath = Path.Combine(_testRootDirectory, "aliases.macro");
        File.WriteAllText(macroPath, "macro");
        var task = new ShortcutTask
        {
            Name = "Alias task",
            MacroFilePath = macroPath,
            Hotkeys = { "Shift+Space", "Ctrl+Space", "Alt+Space" },
            IsEnabled = true,
        };
        service.Tasks.Add(task);

        _ = _fileManager.LoadAsync(macroPath)
            .Returns(Task.FromResult<MacroSequence?>(new MacroSequence { Events = { new MacroEvent() } }));
        var firstPlaybackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPlaybackRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPlaybackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPlaybackRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playbackCount = 0;
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(unusedCallInfo =>
            {
                switch (Interlocked.Increment(ref playbackCount))
                {
                    case 1:
                        _ = firstPlaybackStarted.TrySetResult();
                        return firstPlaybackRelease.Task;
                    case 2:
                        _ = secondPlaybackStarted.TrySetResult();
                        return secondPlaybackRelease.Task;
                    default:
                        throw new InvalidOperationException("Unexpected playback count.");
                }
            });

        var firstAlias = service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 42 }, "Shift+Space"));
        await firstPlaybackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

        await service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 29 }, "Ctrl+Space"));
        _player.Received(1).StopPlayback();

        await service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 42, 29 }, "Ctrl+Shift+Space"));
        _ = playbackCount.Should().Be(1);
        _player.Received(1).StopPlayback();

        _ = firstPlaybackRelease.TrySetResult();
        await firstAlias;
        clock.Advance(TimeSpan.FromMilliseconds(301));

        var thirdAlias = service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 56 }, "Alt+Space"));
        await secondPlaybackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
        _ = playbackCount.Should().Be(2);

        await service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 42, 29 }, "Ctrl+Shift+Space"));
        _ = playbackCount.Should().Be(2);
        _player.Received(1).StopPlayback();

        await service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 42 }, "Shift+Space"));
        _player.Received(2).StopPlayback();

        _ = secondPlaybackRelease.TrySetResult();
        await thirdAlias;

    }

    [Fact]
    public async Task HandleRawInputAsync_DoesNotDuplicateStartWhileMacroLoadIsPending()
    {
        var clock = new FakeTimeProvider();
        using var service = new ShortcutService(
            _fileManager, _playerFactory, _hotkeyService,
            timeProvider: clock, taskRepository: CreateRepository());
        var macroPath = Path.Combine(_testRootDirectory, "pending-start.macro");
        File.WriteAllText(macroPath, "macro");
        var task = new ShortcutTask
        {
            Name = "Pending start",
            MacroFilePath = macroPath,
            Hotkeys = { "Shift+Space", "Ctrl+Space" },
            IsEnabled = true,
        };
        service.Tasks.Add(task);

        var macroLoadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var macroLoadRelease = new TaskCompletionSource<MacroSequence?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadCount = 0;
        var playbackCount = 0;
        _ = _fileManager.LoadAsync(macroPath).Returns(_ =>
        {
            Interlocked.Increment(ref loadCount);
            macroLoadStarted.TrySetResult();
            return macroLoadRelease.Task;
        });
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref playbackCount);
                return Task.CompletedTask;
            });

        var firstAlias = service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 42 }, "Shift+Space"));
        await macroLoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(301));

        var secondAlias = service.HandleRawInputAsync(
            new RawHotkeyInputEventArgs(57, new HashSet<int> { 29 }, "Ctrl+Space"));
        macroLoadRelease.SetResult(new MacroSequence { Events = { new MacroEvent() } });
        await Task.WhenAll(firstAlias, secondAlias);

        _ = loadCount.Should().Be(1);
        _ = playbackCount.Should().Be(1);
    }

    [Fact]
    public async Task OnRawInputReceived_DoesNotExecute_IfDisabled()
    {
        var task = new ShortcutTask
        {
            Hotkeys = { "F5" },
            MacroFilePath = "test.macro",
            IsEnabled = false,
        };
        _service.Tasks.Add(task);

        _service.Start();

        _hotkeyService.RawInputReceived += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
            this,
            new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));

        await _player.DidNotReceive().PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleRawInputAsync_ExecutesScopedTask_WhenFocusedWindowMatchesAnyRule()
    {
        var task = CreateScopedTask("F5");
        task.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowClass,
            MatchMode = TriggerMatchMode.Equals,
            Value = "org.mozilla.firefox",
        });
        task.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowTitle,
            MatchMode = TriggerMatchMode.Contains,
            Value = "CrossMacro",
        });
        _service.Tasks.Add(task);
        _ = _windowManager.IsSupported.Returns(returnThis: true);
        _ = _windowManager.GetActiveWindowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<WindowInfo?>(new WindowInfo
        {
            Class = "org.mozilla.firefox",
            Title = "Mozilla Firefox",
        }));
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.ShortcutExecuted += (_, _) => _ = executed.TrySetResult();

        await _service.HandleRawInputAsync(new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));
        await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

        _ = await _windowManager.Received(1).GetActiveWindowAsync(Arg.Any<CancellationToken>());
        _ = _player.Received(1).PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleRawInputAsync_DoesNotExecuteScopedTask_WhenFocusedWindowDoesNotMatch()
    {
        var task = CreateScopedTask("F5");
        task.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowClass,
            MatchMode = TriggerMatchMode.Contains,
            Value = "firefox",
        });
        _service.Tasks.Add(task);
        _ = _windowManager.IsSupported.Returns(returnThis: true);
        _ = _windowManager.GetActiveWindowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<WindowInfo?>(new WindowInfo
        {
            Class = "org.kde.konsole",
        }));

        await _service.HandleRawInputAsync(new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));

        await _player.DidNotReceive().PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleRawInputAsync_WhenScopedAndGlobalTasksShareHotkey_PrefersScopedMatch()
    {
        var globalTask = CreateScopedTask("F5", "global.macro");
        var scopedTask = CreateScopedTask("F5", "scoped.macro");
        scopedTask.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.ProcessName,
            MatchMode = TriggerMatchMode.Equals,
            Value = "firefox",
        });
        _service.Tasks.Add(globalTask);
        _service.Tasks.Add(scopedTask);
        _ = _windowManager.IsSupported.Returns(returnThis: true);
        _ = _windowManager.GetActiveWindowAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<WindowInfo?>(new WindowInfo
        {
            ProcessName = "firefox",
        }));
        _ = _fileManager.LoadAsync(scopedTask.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.ShortcutExecuted += (_, _) => _ = executed.TrySetResult();

        await _service.HandleRawInputAsync(new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));
        await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

        _ = await _fileManager.Received(1).LoadAsync(scopedTask.MacroFilePath);
        _ = await _fileManager.DidNotReceive().LoadAsync(globalTask.MacroFilePath);
    }

    [Fact]
    public async Task HandleRawInputAsync_WhenActiveWindowLookupIsUnavailable_UsesGlobalFallback()
    {
        var globalTask = CreateScopedTask("F5", "global.macro");
        var scopedTask = CreateScopedTask("F5", "scoped.macro");
        scopedTask.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowClass,
            MatchMode = TriggerMatchMode.Equals,
            Value = "org.mozilla.firefox",
        });
        _service.Tasks.Add(globalTask);
        _service.Tasks.Add(scopedTask);
        _ = _windowManager.IsSupported.Returns(returnThis: false);
        _ = _fileManager.LoadAsync(globalTask.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.ShortcutExecuted += (_, _) => _ = executed.TrySetResult();

        await _service.HandleRawInputAsync(new RawHotkeyInputEventArgs(0, new HashSet<int>(), "F5"));
        await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

        _ = await _windowManager.DidNotReceive().GetActiveWindowAsync(Arg.Any<CancellationToken>());
        _ = await _fileManager.Received(1).LoadAsync(globalTask.MacroFilePath);
        _ = await _fileManager.DidNotReceive().LoadAsync(scopedTask.MacroFilePath);
    }

    [Fact]
    public async Task OnRawKeyReleased_RunWhileHeldHotkey_DoesNotThrowAndStopsPlayer()
    {
        var task = new ShortcutTask
        {
            Name = "Held Macro",
            Hotkeys = { "Ctrl+F5" },
            RunWhileHeld = true,
        };

        var tempFile = Path.GetTempFileName();
        task.MacroFilePath = tempFile;
        task.IsEnabled = true;
        _service.Tasks.Add(task);

        var startedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlaybackTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = _fileManager.LoadAsync(tempFile).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent { Type = EventType.KeyPress, KeyCode = 30, Timestamp = 0 } },
        }));

        _ = _player
            .PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
                .Returns(unusedCallInfo =>
            {
            _ = startedTcs.TrySetResult(true);
                    return releasePlaybackTcs.Task;
            });

        _service.Start();

        try
        {
            _hotkeyService.RawInputReceived += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
                this,
                    new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, "Ctrl+F5"));

        _ = await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
    
            var releaseException = Record.Exception(() =>
                _hotkeyService.RawKeyReleased += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
                    this,
                    new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, string.Empty)));

            _ = releaseException.Should().BeNull();

            _player.Received(1).StopPlayback();
        }
        finally
        {
            _ = releasePlaybackTcs.TrySetResult(true);
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task HandleRawInputAsync_WhenHeldScopedHotkeyIsReleasedDuringWindowLookup_DoesNotStartPlayback()
    {
        var task = new ShortcutTask
        {
            Name = "Held Browser Macro",
            Hotkeys = { "Ctrl+F5" },
            RunWhileHeld = true,
            MacroFilePath = Path.GetTempFileName(),
        };
        task.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowClass,
            MatchMode = TriggerMatchMode.Equals,
            Value = "org.mozilla.firefox",
        });
        task.IsEnabled = true;
        _service.Tasks.Add(task);
        var windowLookup = new TaskCompletionSource<WindowInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadCalls = 0;
        _ = _windowManager.GetActiveWindowAsync(Arg.Any<CancellationToken>()).Returns(windowLookup.Task);
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(_ =>
        {
            loadCalls++;
            return Task.FromResult<MacroSequence?>(new MacroSequence { Events = { new MacroEvent() } });
        });

        try
        {
            _service.Start();
            var inputTask = _service.HandleRawInputAsync(
                new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, "Ctrl+F5"));

            _hotkeyService.RawKeyReleased += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
                this,
                new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, string.Empty));
            _ = windowLookup.TrySetResult(new WindowInfo { Class = "org.mozilla.firefox" });

            await inputTask;

            _ = loadCalls.Should().Be(0);
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task HandleRawInputAsync_WhenHeldHotkeyIsReleasedDuringMacroLoad_DoesNotStartPlayback()
    {
        var task = new ShortcutTask
        {
            Name = "Held Macro",
            Hotkeys = { "Ctrl+F5" },
            RunWhileHeld = true,
            MacroFilePath = Path.GetTempFileName(),
            IsEnabled = true,
        };
        _service.Tasks.Add(task);
        var macroLoad = new TaskCompletionSource<MacroSequence?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var macroLoadStarted = new AsyncSignal();
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(_ =>
        {
            macroLoadStarted.Signal();
            return macroLoad.Task;
        });

        try
        {
            _service.Start();
            var inputTask = _service.HandleRawInputAsync(
                new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, "Ctrl+F5"));
            await macroLoadStarted.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

            _hotkeyService.RawKeyReleased += Raise.Event<EventHandler<RawHotkeyInputEventArgs>>(
                this,
                new RawHotkeyInputEventArgs(63, new HashSet<int> { 29 }, string.Empty));
            _ = macroLoad.TrySetResult(new MacroSequence { Events = { new MacroEvent() } });

            await inputTask;

            await _player.DidNotReceive().PlayAsync(
                Arg.Any<MacroSequence>(),
                Arg.Any<PlaybackOptions>(),
                Arg.Any<CancellationToken>());
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task SwitchingToReleaseOnlyDuringLoad_DiscardsTheOriginalPress()
    {
        var path = Path.Combine(_testRootDirectory, "switch.macro");
        await File.WriteAllTextAsync(path, "macro", TestContext.Current.CancellationToken);
        var task = new ShortcutTask { MacroFilePath = path, IsEnabled = true, Hotkeys = { "F5" } };
        _service.Tasks.Add(task);
        _service.Start();
        var loaded = new TaskCompletionSource<MacroSequence?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = _fileManager.LoadAsync(path).Returns(loaded.Task);

        var press = _service.HandleRawInputAsync(new RawHotkeyInputEventArgs(63, new HashSet<int>(), "F5"));
        _ = _fileManager.Received(1).LoadAsync(path);
        var edited = AutomationTaskSnapshots.Copy(task);
        edited.RunOnRelease = true;
        await _service.CommitAsync([edited], TestContext.Current.CancellationToken);
        loaded.SetResult(new MacroSequence { Events = { new MacroEvent() } });
        await press.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.Current.CancellationToken);

        await _player.DidNotReceive().PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunTaskAsync_WhenRunWhileHeld_ExecutesWithoutAnActiveHotkey()
    {
        var task = new ShortcutTask
        {
            Name = "Manual Held Macro",
            Hotkeys = { "Ctrl+F5" },
            RunWhileHeld = true,
            MacroFilePath = Path.GetTempFileName(),
            IsEnabled = true,
        };
        _service.Tasks.Add(task);
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        try
        {
            await _service.RunTaskAsync(task.Id, TestContext.Current.CancellationToken);

            await _player.Received(1).PlayAsync(
                Arg.Any<MacroSequence>(),
                Arg.Is<PlaybackOptions>(options => options.Loop && options.RepeatCount == 0),
                Arg.Any<CancellationToken>());
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task RunTaskAsync_WhenAnEventSubscriberThrows_StillCompletesTheRun()
    {
        var task = new ShortcutTask
        {
            Name = "Throwing Subscriber",
            Hotkeys = { "Ctrl+F5" },
            MacroFilePath = Path.GetTempFileName(),
            IsEnabled = true,
        };
        _service.Tasks.Add(task);
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _service.ShortcutStarting += (_, _) => throw new InvalidOperationException("starting subscriber failed");
        _service.ShortcutExecuted += (_, _) => throw new InvalidOperationException("executed subscriber failed");

        try
        {
            await _service.RunTaskAsync(task.Id, TestContext.Current.CancellationToken);

            await _player.Received(1).PlayAsync(
                Arg.Any<MacroSequence>(),
                Arg.Any<PlaybackOptions>(),
                Arg.Any<CancellationToken>());
            _ = task.LastStatus.Should().Be("Success");
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task RunTaskAsync_WhenPlayerIsBusy_ReportsSkippedStatus()
    {
        var task = new ShortcutTask
        {
            Name = "Busy",
            Hotkeys = { "Ctrl+F6" },
            MacroFilePath = Path.GetTempFileName(),
            IsEnabled = true,
        };
        _service.Tasks.Add(task);
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new PlaybackAlreadyInProgressException()));

        try
        {
            await _service.RunTaskAsync(task.Id, TestContext.Current.CancellationToken);

            _ = task.LastStatus.Should().Be("Skipped (playback busy)");
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task RunTaskAsync_WhenUnrelatedErrorMentionsProgress_ReportsError()
    {
        var task = new ShortcutTask
        {
            Name = "Unrelated",
            Hotkeys = { "Ctrl+F7" },
            MacroFilePath = Path.GetTempFileName(),
            IsEnabled = true,
        };
        _service.Tasks.Add(task);
        _ = _fileManager.LoadAsync(task.MacroFilePath).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
        {
            Events = { new MacroEvent() },
        }));
        _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("A hotkey capture is already in progress.")));

        try
        {
            await _service.RunTaskAsync(task.Id, TestContext.Current.CancellationToken);

            _ = task.LastStatus.Should().StartWith("Error");
        }
        finally
        {
            File.Delete(task.MacroFilePath);
        }
    }

    [Fact]
    public async Task RunTaskAsync_WhenCancelledDuringPlayback_UpdatesTaskAsStopped()
    {
        var tempFile = Path.GetTempFileName();
        using var cts = new CancellationTokenSource();

        // The service marshals status updates through the synchronization context captured
        // at construction. xUnit's async context does not serialize posted callbacks with
        // await continuations, so build a dedicated service with no ambient context to make
        // SafeUpdate run inline and the post-await assertion deterministic.
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncContext: null);

        try
        {
            using var service = new ShortcutService(_fileManager, _playerFactory, _hotkeyService, CreateRepository());
            var task = new ShortcutTask
            {
                Name = "Manual Run",
                Hotkeys = { "F5" },
                MacroFilePath = tempFile,
                IsEnabled = true,
            };

            service.Tasks.Add(task);
            _ = _fileManager.LoadAsync(tempFile).Returns(Task.FromResult<MacroSequence?>(new MacroSequence
            {
                Events = { new MacroEvent { Type = EventType.KeyPress, KeyCode = 30 } },
            }));

            var playbackStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = _player.PlayAsync(Arg.Any<MacroSequence>(), Arg.Any<PlaybackOptions>(), Arg.Any<CancellationToken>())
                .Returns(ci =>
                {
                    _ = playbackStarted.TrySetResult(true);
                    return Task.Delay(Timeout.Infinite, ci.ArgAt<CancellationToken>(2));
                });

            var runTask = service.RunTaskAsync(task.Id, cts.Token);
            _ = await playbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
            await cts.CancelAsync();
            await runTask;

            _ = task.LastStatus.Should().Be("Stopped");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task SaveAsync_AndLoadAsync_RoundTripPreservesPersistedContractAndComputedState()
    {
        var persistedTask = new ShortcutTask
        {
            Name = "Launch Macro",
            MacroFilePath = "/tmp/sample.macro",
            Hotkeys = { "Ctrl+Shift+M" },
            PlaybackSpeed = 2.5,
            IsEnabled = true,
            LoopEnabled = true,
            RepeatCount = 4,
            RepeatDelayMs = 125,
            LastStatus = "Success",
            LastTriggeredTime = new DateTime(2026, 4, 27, 10, 30, 0, DateTimeKind.Utc),
        };
        persistedTask.WindowRules.Add(new ShortcutWindowRule
        {
            Field = TriggerField.WindowClass,
            MatchMode = TriggerMatchMode.Contains,
            Value = "firefox",
        });

        _service.Tasks.Add(persistedTask);

        await _service.SaveAsync();

        var savedJson = await File.ReadAllTextAsync(_shortcutsFilePath, TestContext.Current.CancellationToken);
        _ = savedJson.Should().Contain("\"macroFilePath\"");
        _ = savedJson.Should().Contain("\"hotkeys\"");
        _ = savedJson.Should().NotContain("\"hotkeyString\"");
        _ = savedJson.Should().Contain("\"loopEnabled\": true");
        _ = savedJson.Should().NotContain("\"isLoopEnabled\"");

        using var reloadedService = new ShortcutService(_fileManager, _playerFactory, _hotkeyService, CreateRepository());

        try
        {
            await reloadedService.LoadAsync();

            _ = reloadedService.Tasks.Should().ContainSingle();
            var loadedTask = reloadedService.Tasks[0];
            _ = loadedTask.Name.Should().Be("Launch Macro");
            _ = loadedTask.MacroFilePath.Should().Be("/tmp/sample.macro");
            _ = loadedTask.Hotkeys.Should().ContainSingle().Which.Should().Be("Ctrl+Shift+M");
            _ = loadedTask.PlaybackSpeed.Should().Be(2.5);
            _ = loadedTask.IsEnabled.Should().BeTrue();
            _ = loadedTask.LoopEnabled.Should().BeTrue();
            _ = loadedTask.RunWhileHeld.Should().BeFalse();
            _ = loadedTask.IsLoopEnabled.Should().BeTrue();
            _ = loadedTask.CanBeEnabled.Should().BeTrue();
            _ = loadedTask.RepeatCount.Should().Be(4);
            _ = loadedTask.RepeatDelayMs.Should().Be(125);
            _ = loadedTask.WindowRules.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(persistedTask.WindowRules.Single());
            _ = loadedTask.LastStatus.Should().Be("Success");
            _ = loadedTask.LastTriggeredTime.Should().Be(new DateTime(2026, 4, 27, 10, 30, 0, DateTimeKind.Utc));
        }
        finally
        {
            reloadedService.Dispose();
        }
    }

    [Fact]
    public async Task LoadAsync_UsesExplicitShortcutTaskContextContract()
    {
        var expectedTasks = new List<ShortcutTask>
        {
            new()
            {
                Name = "Typed Context Task",
                MacroFilePath = "typed.macro",
                Hotkeys = { "F6" },
                RunWhileHeld = true,
                RepeatDelayMs = 42,
            },
        };

        await File.WriteAllTextAsync(
            _shortcutsFilePath,
            JsonSerializer.Serialize(expectedTasks, CrossMacroJsonContext.Default.ListShortcutTask),
            TestContext.Current.CancellationToken);

        await _service.LoadAsync();

        _ = _service.Tasks.Should().ContainSingle();
        var loadedTask = _service.Tasks[0];
        _ = loadedTask.Name.Should().Be("Typed Context Task");
        _ = loadedTask.RunWhileHeld.Should().BeTrue();
        _ = loadedTask.LoopEnabled.Should().BeFalse();
        _ = loadedTask.IsLoopEnabled.Should().BeTrue();
        _ = loadedTask.RepeatDelayMs.Should().Be(42);
    }

    private ShortcutTask CreateScopedTask(string hotkey, string macroFileName = "test.macro")
    {
        var filePath = Path.Combine(_testRootDirectory, macroFileName);
        File.WriteAllText(filePath, "macro");

        return new ShortcutTask
        {
            Name = "Scoped task",
            Hotkeys = { hotkey },
            MacroFilePath = filePath,
            IsEnabled = true,
        };
    }
}
