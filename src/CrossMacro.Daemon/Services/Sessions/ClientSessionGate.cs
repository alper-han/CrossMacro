
namespace CrossMacro.Daemon.Services.Sessions;

/// <summary>
/// Keeps one client's access to the physical input devices tied to its login session. While the session is not
/// the foreground session of its seat, captured events are not forwarded and simulation is refused. Access
/// returns by itself when the session becomes active again: users lock their screen and come back to a running
/// automation without reconnecting or authenticating again.
/// </summary>
internal sealed class ClientSessionGate : IAsyncDisposable
{
    internal static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);

    internal const string InactiveMessage =
        "The client's login session is not the active session of its seat; input is suspended until it becomes active again.";

    internal const string InterruptedMessage =
        "Input was stopped because the client's login session left the foreground while keys or buttons were held; they were released. Start the automation again.";

    private readonly IClientSessionActivity _activity;
    private readonly Func<Task> _onDeactivated;
    private readonly TimeSpan _pollInterval;
    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _transitions = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource _inactiveSignal = new();
    private Task? _pollTask;
    private volatile bool _active;
    private int _epoch;
    private bool _disposed;

    /// <param name="activity">The client's session.</param>
    /// <param name="onDeactivated">Runs after the session left the foreground, for example to release keys the
    /// client left pressed on the virtual device. It must handle its own failures. No other transition is
    /// published until it has completed.</param>
    /// <param name="pollInterval">How often the session is checked while the client is idle.</param>
    internal ClientSessionGate(IClientSessionActivity activity, Func<Task> onDeactivated, TimeSpan? pollInterval = null)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _onDeactivated = onDeactivated ?? throw new ArgumentNullException(nameof(onDeactivated));
        _pollInterval = pollInterval ?? DefaultPollInterval;
        if (_pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), "Poll interval must be positive.");
        }

        _active = QueryActivity();
        if (!_active)
        {
            _inactiveSignal.Cancel();
        }

        Log.Information(
            "[SessionGate] Client is bound to {Session}; currently {State}",
            _activity.Description,
            _active ? "active" : "inactive");
    }

    /// <summary>The last observed state; cheap enough to read for every captured event.</summary>
    public bool IsActive => _active;

    /// <summary>
    /// Canceled the moment the session leaves the foreground, and already canceled while it is inactive.
    /// Long running work such as a simulation batch links to it so it stops mid-flight.
    /// </summary>
    public CancellationToken InactiveToken
    {
        get
        {
            lock (_sync)
            {
                return _inactiveSignal.Token;
            }
        }
    }

    /// <summary>
    /// Reads the observed state with its epoch, which changes on every transition. Work stamped with the epoch
    /// can tell through <see cref="IsActiveSince"/> that the session left the foreground in between, even when
    /// it is active again by then.
    /// </summary>
    public bool TryGetActiveEpoch(out int epoch)
    {
        lock (_sync)
        {
            epoch = _epoch;
            return _active;
        }
    }

    /// <summary>Whether the session is active and has not left the foreground since <paramref name="epoch"/> was read.</summary>
    public bool IsActiveSince(int epoch)
    {
        lock (_sync)
        {
            return _active && _epoch == epoch;
        }
    }

    /// <summary>
    /// Asks the login manager instead of returning the last observed state, without changing the gate. Meant for
    /// input that must not wait for the next poll, such as a key press that could be another user's typing.
    /// </summary>
    public bool IsActiveNow() => QueryActivity();

    /// <summary>Starts polling the session in the background so a switch is noticed while the client is idle.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _pollTask is not null)
            {
                return;
            }

            _pollTask = PollAsync();
        }
    }

    /// <summary>
    /// Re-reads the session state now. Requests call this before acting so they never rely on a state that is
    /// up to one poll interval old. Refreshes run one at a time, so an older answer never overwrites a newer
    /// one and the session is not reported active again before the cleanup of the previous switch is done.
    /// </summary>
    /// <returns>Whether the session is active.</returns>
    public async Task<bool> RefreshAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return _active;
            }
        }

        await _transitions.WaitAsync().ConfigureAwait(false);
        try
        {
            var active = QueryActivity();
            CancellationTokenSource? signalToCancel = null;

            lock (_sync)
            {
                if (_disposed || active == _active)
                {
                    return active;
                }

                _active = active;
                _epoch++;
                if (active)
                {
                    _inactiveSignal = new CancellationTokenSource();
                }
                else
                {
                    signalToCancel = _inactiveSignal;
                }
            }

            if (active)
            {
                Log.Information("[SessionGate] {Session} is active again; input resumed", _activity.Description);
                return true;
            }

            Log.Information("[SessionGate] {Session} is no longer active; input suspended", _activity.Description);
            await signalToCancel!.CancelAsync().ConfigureAwait(false);
            await _onDeactivated().ConfigureAwait(false);
            return false;
        }
        finally
        {
            _ = _transitions.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pollTask;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pollTask = _pollTask;
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (pollTask is not null)
        {
            await pollTask.ConfigureAwait(false);
        }

        // A refresh that already started finishes its cleanup before the session's resources go away.
        await _transitions.WaitAsync().ConfigureAwait(false);
        _transitions.Dispose();
        _shutdown.Dispose();
        _inactiveSignal.Dispose();
    }

    private async Task PollAsync()
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false))
            {
                _ = await RefreshAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Session ended.
        }
    }

    private bool QueryActivity()
    {
        try
        {
            return _activity.IsActive();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "[SessionGate] Could not determine the state of {Session}; treating it as inactive", _activity.Description);
            return false;
        }
    }
}
