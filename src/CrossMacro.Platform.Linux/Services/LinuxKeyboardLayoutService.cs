using CrossMacro.Platform.Abstractions.Input.Keyboard;
using CrossMacro.Platform.Linux.Services.Keyboard;

namespace CrossMacro.Platform.Linux.Services;

/// <summary>
/// Linux keyboard layout service: combines layout detection, keycode mapping and XKB state.
/// </summary>
public sealed class LinuxKeyboardLayoutService : IKeyboardLayoutService, IDisposable
{
    private readonly ILinuxKeyCodeMapper _keyCodeMapper;
    private readonly IXkbStateManager _xkbState;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _lifetimeGate = new();
    private static readonly TimeSpan InitializationTimeout = TimeSpan.FromSeconds(2);
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    internal Task InitializationTask { get; }
    internal Task MonitorTask { get; }
    internal static readonly TimeSpan LayoutRefreshInterval = TimeSpan.FromSeconds(5);
    private string? _activeLayout;
    private bool _disposed;
    private bool _cancellationRequested;
    private bool _ctsDisposed;

    public LinuxKeyboardLayoutService(
        ILinuxLayoutDetector layoutDetector,
        ILinuxKeyCodeMapper keyCodeMapper,
        IXkbStateManager xkbState)
        : this(layoutDetector, keyCodeMapper, xkbState, TimeProvider.System)
    {
    }

    internal LinuxKeyboardLayoutService(
        ILinuxLayoutDetector layoutDetector,
        ILinuxKeyCodeMapper keyCodeMapper,
        IXkbStateManager xkbState,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(layoutDetector);
        _keyCodeMapper = keyCodeMapper;
        _xkbState = xkbState;

        InitializationTask = DetectAndApplyAsync(layoutDetector, initial: true, _cts.Token);
        MonitorTask = MonitorLayoutAsync(layoutDetector, clock, _cts.Token);
        _ = MonitorTask.ContinueWith(
            static (task, state) => ((LinuxKeyboardLayoutService)state!).DisposeCancellationTokenSource(task),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task MonitorLayoutAsync(ILinuxLayoutDetector detector, TimeProvider clock, CancellationToken cancellationToken)
    {
        await InitializationTask.ConfigureAwait(false);
        try
        {
            // Desktop layout sources don't share a change notification. Never query them on the input thread.
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(LayoutRefreshInterval, clock, cancellationToken).ConfigureAwait(false);
                await DetectAndApplyAsync(detector, initial: false, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disposed while waiting for the next refresh.
        }
    }

    private async Task DetectAndApplyAsync(ILinuxLayoutDetector layoutDetector, bool initial, CancellationToken cancellationToken)
    {
        try
        {
            var layout = await layoutDetector.DetectLayoutAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(layout))
            {
                InitializeXkb(layout);
            }
            else if (initial)
            {
                InitializeXkb("us");
            }
        }
        catch (OperationCanceledException)
        {
            Log.Debug("[LinuxKeyboardLayoutService] Layout detection canceled");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[LinuxKeyboardLayoutService] Failed to detect keyboard layout");
            if (initial)
            {
                InitializeXkb("us");
            }
        }
    }

    private void InitializeXkb(string layout)
    {
        lock (_lifetimeGate)
        {
            if (_disposed || string.Equals(layout, _activeLayout, StringComparison.Ordinal))
            {
                return;
            }

            var generation = _xkbState.Generation;
            _xkbState.Initialize(layout);
            if (_xkbState.IsInitialized && _xkbState.Generation != generation)
            {
                _activeLayout = layout;
            }
        }
    }

    /// <inheritdoc />
    public string GetKeyName(int keyCode)
    {
        EnsureXkbInitialized();
        lock (_lifetimeGate)
        {
            ThrowIfDisposed();
            return _keyCodeMapper.GetKeyName(keyCode);
        }
    }

    /// <inheritdoc />
    public int GetKeyCode(string keyName)
    {
        EnsureXkbInitialized();
        lock (_lifetimeGate)
        {
            ThrowIfDisposed();
            return _keyCodeMapper.GetKeyCode(keyName);
        }
    }

    /// <inheritdoc />
    public char? GetCharFromKeyCode(int keyCode, bool leftShift, bool rightShift, bool rightAlt, bool leftAlt, bool leftCtrl, bool capsLock)
    {
        ThrowIfDisposedUnderGate();
        EnsureXkbInitialized();
        bool shift = leftShift || rightShift;
        bool altGr = rightAlt;
        lock (_lifetimeGate)
        {
            ThrowIfDisposed();
            return _xkbState.GetCharFromKeyCode(keyCode, shift, altGr, capsLock);
        }
    }

    /// <inheritdoc />
    public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c)
    {
        ThrowIfDisposedUnderGate();
        EnsureXkbInitialized();
        lock (_lifetimeGate)
        {
            ThrowIfDisposed();
            return _xkbState.GetInputForChar(c);
        }
    }

    /// <summary>
    /// Briefly waits for background initialization so XKB-dependent queries don't fall back
    /// to the US-default layout.
    /// </summary>
    private void EnsureXkbInitialized()
    {
        if (InitializationTask.IsCompleted)
        {
            return;
        }

        try
        {
            // Share one startup budget across lookups, even when loading many saved shortcuts.
            var remaining = InitializationTimeout - Stopwatch.GetElapsedTime(_startedAt);
            if (remaining > TimeSpan.Zero)
            {
                _ = InitializationTask.Wait(remaining, CancellationToken.None);
            }
        }
        catch (AggregateException)
        {
            // Detection logs its own failures.
        }
    }

    public void Dispose()
    {
        lock (_lifetimeGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _cts.Cancel();

        lock (_lifetimeGate)
        {
            _cancellationRequested = true;
            _xkbState.Dispose();

            if (MonitorTask.IsCompleted)
            {
                DisposeCancellationTokenSourceUnderGate();
            }
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void DisposeCancellationTokenSource(Task initializationTask)
    {
        _ = initializationTask.Exception;

        lock (_lifetimeGate)
        {
            if (_disposed && _cancellationRequested)
            {
                DisposeCancellationTokenSourceUnderGate();
            }
        }
    }

    private void DisposeCancellationTokenSourceUnderGate()
    {
        if (_ctsDisposed)
        {
            return;
        }

        _cts.Dispose();
        _ctsDisposed = true;
    }

    private void ThrowIfDisposedUnderGate()
    {
        lock (_lifetimeGate)
        {
            ThrowIfDisposed();
        }
    }
}
