using CrossMacro.Infrastructure.Services.Hotkeys;
using CrossMacro.Platform.Abstractions.Input.Keyboard;
using Microsoft.Extensions.Time.Testing;

namespace CrossMacro.Platform.Linux.Tests.Services.Keyboard;

public sealed class LinuxKeyboardLayoutServiceTests : IDisposable
{
    private readonly LinuxKeyboardLayoutService _service;

    public LinuxKeyboardLayoutServiceTests()
    {
        var layoutDetector = new CompletedLayoutDetector();
        var xkbState = new NoOpXkbStateManager();
        var keyMapper = new LinuxKeyCodeMapper();
        _service = new LinuxKeyboardLayoutService(layoutDetector, keyMapper, xkbState);
    }

    [Fact]
    public void GetKeyName_ReturnsCorrectFallback_ForStandardKeys()
    {
        Assert.Equal("A", _service.GetKeyName(30));
        Assert.Equal("Space", _service.GetKeyName(57));
        Assert.Equal("Enter", _service.GetKeyName(28));
    }

    [Fact]
    public void GetKeyCode_ReturnsCorrectFallback_ForStandardNames()
    {
        Assert.Equal(30, _service.GetKeyCode("A"));
        Assert.Equal(57, _service.GetKeyCode("Space"));
        Assert.Equal(29, _service.GetKeyCode("Ctrl"));
    }

    [Theory]
    [InlineData(29, "Ctrl")]
    [InlineData(97, "Ctrl")]
    [InlineData(42, "Shift")]
    [InlineData(54, "Shift")]
    [InlineData(56, "Alt")]
    [InlineData(100, "AltGr")]
    [InlineData(125, "Super")]
    public void GetKeyName_ShouldReturnCorrectModifierKeys(int keyCode, string expectedName)
    {
        Assert.Equal(expectedName, _service.GetKeyName(keyCode));
    }

    [Theory]
    [InlineData(59, "F1")]
    [InlineData(68, "F10")]
    [InlineData(87, "F11")]
    [InlineData(88, "F12")]
    [InlineData(183, "F13")]
    [InlineData(194, "F24")]
    [InlineData(82, "Numpad0")]
    [InlineData(79, "Numpad1")]
    [InlineData(80, "Numpad2")]
    [InlineData(81, "Numpad3")]
    [InlineData(75, "Numpad4")]
    [InlineData(76, "Numpad5")]
    [InlineData(77, "Numpad6")]
    [InlineData(71, "Numpad7")]
    [InlineData(72, "Numpad8")]
    [InlineData(73, "Numpad9")]
    [InlineData(74, "Numpad-")]
    [InlineData(78, "Numpad+")]
    [InlineData(55, "Numpad*")]
    [InlineData(98, "Numpad/")]
    [InlineData(96, "NumpadEnter")]
    [InlineData(83, "Numpad.")]
    [InlineData(117, "Numpad=")]
    [InlineData(69, "NumLock")]
    [InlineData(70, "ScrollLock")]
    [InlineData(58, "CapsLock")]
    [InlineData(99, "PrintScreen")]
    [InlineData(119, "Pause")]
    public void GetKeyName_ShouldRoundTripNamedKeys(int keyCode, string expectedName)
    {
        Assert.Equal(expectedName, _service.GetKeyName(keyCode));
        Assert.Equal(keyCode, _service.GetKeyCode(expectedName));
    }

    [Fact]
    public void LinuxKeyCodeRegistry_AllKeyNames_DoesNotExposeMutableRegistry()
    {
        var names = LinuxKeyCodeRegistry.AllKeyNames;

        Assert.IsAssignableFrom<IReadOnlyDictionary<int, string>>(names);
        var mutableView = Assert.IsAssignableFrom<IDictionary<int, string>>(names);
        _ = Assert.Throws<NotSupportedException>(() => mutableView.Add(999, "MUTATED"));
        Assert.Equal("KEY_ESC", names[1]);
    }

    public void Dispose() => _service.Dispose();

    [Theory]
    [InlineData("us")]
    [InlineData("us+dvorak")]
    [InlineData("tr")]
    [InlineData("tr+f")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("ru")]
    public void NativeLayout_CapturedChordsResolveToTheSamePhysicalKeys(string layout)
    {
        Assert.SkipUnless(NativeLibrary.TryLoad("libxkbcommon.so.0", out var library), "The native XKB library is required.");
        NativeLibrary.Free(library);
        var detector = Substitute.For<ILinuxLayoutDetector>();
        _ = detector.DetectLayoutAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(layout));
        var xkb = new XkbStateManager();
        using var service = new LinuxKeyboardLayoutService(detector, new LinuxKeyCodeMapper(xkb), xkb);
        Assert.True(xkb.IsInitialized);
        var mapper = new KeyCodeMapper(service);
        var builder = new HotkeyStringBuilder(mapper);
        var normalizer = new ShortcutHotkeyNormalizer(mapper, builder);
        var parser = new HotkeyParser(mapper);
        var modifiers = new HashSet<int> { InputEventCode.KEY_LEFTCTRL };
        foreach (var code in Enumerable.Range(InputEventCode.KEY_ESC, InputEventCode.KEY_KPDOT)
            .Append(InputEventCode.KEY_102ND).Append(InputEventCode.KEY_KPENTER).Append(InputEventCode.KEY_KPSLASH))
        {
            if (InputEventCode.IsModifierKey(code))
            {
                continue;
            }

            var chord = builder.Build(code, modifiers);
            Assert.True(normalizer.TryNormalize(chord, out var normalized, out var error), $"{layout}: {chord}: {error}");
            Assert.Equal(chord, normalized);
            Assert.Equal(code, parser.Parse(normalized!).MainKey);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstShortcutLookup_UsesPendingLayoutInsteadOfUsFallback(bool resolveName)
    {
        var detector = Substitute.For<ILinuxLayoutDetector>();
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = detector.DetectLayoutAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        var xkb = Substitute.For<IXkbStateManager>();
        var initialized = false;
        xkb.When(state => state.Initialize("de")).Do(_ => initialized = true);
        _ = xkb.IsInitialized.Returns(_ => initialized);
        _ = xkb.GetUtf8String(InputEventCode.KEY_Y + X11InputCodes.KeycodeOffset).Returns("z");
        _ = xkb.GetUtf8String(InputEventCode.KEY_Z + X11InputCodes.KeycodeOffset).Returns("y");
        using var service = new LinuxKeyboardLayoutService(detector, new LinuxKeyCodeMapper(xkb), xkb);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = Task.Run(() =>
        {
            started.SetResult();
            if (resolveName)
            {
                Assert.Equal("Z", service.GetKeyName(InputEventCode.KEY_Y));
            }
            else
            {
                Assert.Equal(InputEventCode.KEY_Y, service.GetKeyCode("Z"));
            }
        }, TestContext.Current.CancellationToken);

        await started.Task;
        pending.SetResult("de");
        await lookup;
    }

    [Fact]
    public async Task LayoutChanges_RefreshBothDirectionsWithoutRebuildingUnchangedOrMissingLayouts()
    {
        var clock = new FakeTimeProvider();
        var detector = Substitute.For<ILinuxLayoutDetector>();
        _ = detector.DetectLayoutAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<string?>("us"), Task.FromResult<string?>("us"),
            Task.FromResult<string?>(null), Task.FromResult<string?>("tr+f"));
        var xkb = Substitute.For<IXkbStateManager>();
        var generation = 0;
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        xkb.When(state => state.Initialize(Arg.Any<string>())).Do(call =>
        {
            generation++;
            if (call.Arg<string>() is "tr+f")
            {
                changed.SetResult();
            }
        });
        _ = xkb.IsInitialized.Returns(_ => true);
        _ = xkb.Generation.Returns(_ => generation);
        _ = xkb.GetUtf8String(16 + X11InputCodes.KeycodeOffset).Returns(_ => generation is 1 ? "q" : "f");
        _ = xkb.GetUtf8String(33 + X11InputCodes.KeycodeOffset).Returns(_ => generation is 1 ? "f" : "a");
        using var service = new LinuxKeyboardLayoutService(detector, new LinuxKeyCodeMapper(xkb), xkb, clock);
        Assert.Equal(33, service.GetKeyCode("F"));
        Assert.Equal("Q", service.GetKeyName(16));

        for (var i = 0; i < 3; i++)
        {
            clock.Advance(LinuxKeyboardLayoutService.LayoutRefreshInterval);
        }

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.Equal("F", service.GetKeyName(16));
        Assert.Equal(16, service.GetKeyCode("F"));
        Assert.Equal(2, generation);
    }

    [Fact]
    public async Task Dispose_CancelsPendingRefreshAndIgnoresItsLateResult()
    {
        var clock = new FakeTimeProvider();
        var detector = Substitute.For<ILinuxLayoutDetector>();
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = detector.DetectLayoutAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult<string?>("us"),
            call =>
            {
                started.SetResult(call.Arg<CancellationToken>());
                return pending.Task;
            });
        var xkb = new DisposalAwareXkbStateManager();
        var service = new LinuxKeyboardLayoutService(detector, new LinuxKeyCodeMapper(xkb), xkb, clock);
        clock.Advance(LinuxKeyboardLayoutService.LayoutRefreshInterval);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);

        service.Dispose();
        pending.SetResult("de");
        await service.MonitorTask.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(token.IsCancellationRequested);
        Assert.False(xkb.InitializeAfterDispose);
    }

    [Fact]
    public async Task Dispose_WhenDetectorIgnoresCancellation_DoesNotWaitAndPreventsPostDisposalInitialization()
    {
        var detector = new DelayedLayoutDetector();
        var xkbState = new DisposalAwareXkbStateManager();
        var service = new LinuxKeyboardLayoutService(
            detector,
            Substitute.For<ILinuxKeyCodeMapper>(),
            xkbState);

        await detector.Started.Task.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None);
        var disposeTask = Task.Run(service.Dispose, CancellationToken.None);

        // The detector is still pending and ignores cancellation: disposal must not wait for it.
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);
        await xkbState.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None);
        detector.Fail(new InvalidOperationException("Controlled detector failure"));
        await service.InitializationTask.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None);

        Assert.False(xkbState.InitializeAfterDispose);
    }

    private sealed class DelayedLayoutDetector : ILinuxLayoutDetector
    {
        private readonly TaskCompletionSource<string?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> DetectLayoutAsync(CancellationToken cancellationToken = default)
        {
            Started.SetResult();
            return _completion.Task;
        }

        public void Fail(Exception exception) => _completion.SetException(exception);
    }

    private sealed class CompletedLayoutDetector : ILinuxLayoutDetector
    {
        public Task<string?> DetectLayoutAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("us");
    }

    private sealed class NoOpXkbStateManager : IXkbStateManager
    {
        public bool IsInitialized => false;

        public int Generation => 0;

        public void Initialize(string? layout) { }

        public string? GetUtf8String(uint keycode) => null;

        public char? GetCharFromKeyCode(int keyCode, bool shift, bool altGr, bool capsLock) => null;

        public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c) => null;

        public void Dispose() { }
    }

    private sealed class DisposalAwareXkbStateManager : IXkbStateManager
    {
        private bool _disposed;

        public bool InitializeAfterDispose { get; private set; }

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsInitialized => false;

        public int Generation => 0;

        public void Initialize(string? layout)
        {
            InitializeAfterDispose = _disposed;
        }

        public string? GetUtf8String(uint keycode) => null;

        public char? GetCharFromKeyCode(int keyCode, bool shift, bool altGr, bool capsLock) => null;

        public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c) => null;

        public void Dispose()
        {
            _disposed = true;
            _ = Disposed.TrySetResult();
        }
    }
}
