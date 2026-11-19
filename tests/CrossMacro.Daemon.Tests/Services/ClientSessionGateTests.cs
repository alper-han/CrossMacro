namespace CrossMacro.Daemon.Tests.Services;

public sealed class ClientSessionGateTests
{
    private sealed class ThrowingActivity : IClientSessionActivity
    {
        public string Description => "throwing session";

        public bool IsActive() => throw new InvalidOperationException("logind went away");
    }

    [Fact]
    public async Task RefreshAsync_WhenSessionLeavesForeground_ShouldCancelTokenAndRunDeactivationOnce()
    {
        var activity = new FakeClientSessionActivity();
        var deactivations = 0;
        await using var gate = new ClientSessionGate(activity, () =>
        {
            deactivations++;
            return Task.CompletedTask;
        });
        var tokenWhileActive = gate.InactiveToken;
        Assert.True(gate.IsActive);
        Assert.False(tokenWhileActive.IsCancellationRequested);

        activity.Active = false;

        Assert.False(await gate.RefreshAsync());
        Assert.False(await gate.RefreshAsync());
        Assert.False(gate.IsActive);
        Assert.True(tokenWhileActive.IsCancellationRequested);
        Assert.True(gate.InactiveToken.IsCancellationRequested);
        Assert.Equal(1, deactivations);
    }

    [Fact]
    public async Task RefreshAsync_WhenSessionReturns_ShouldIssueFreshTokenWithoutDeactivating()
    {
        var activity = new FakeClientSessionActivity(active: false);
        var deactivations = 0;
        await using var gate = new ClientSessionGate(activity, () =>
        {
            deactivations++;
            return Task.CompletedTask;
        });
        Assert.False(gate.IsActive);
        Assert.True(gate.InactiveToken.IsCancellationRequested);

        activity.Active = true;

        Assert.True(await gate.RefreshAsync());
        Assert.True(gate.IsActive);
        Assert.False(gate.InactiveToken.IsCancellationRequested);
        Assert.Equal(0, deactivations);
    }

    [Fact]
    public async Task IsActive_WhenActivityThrows_ShouldFailClosed()
    {
        await using var gate = new ClientSessionGate(new ThrowingActivity(), static () => Task.CompletedTask);

        Assert.False(gate.IsActive);
        Assert.False(await gate.RefreshAsync());
    }

    [Fact]
    public async Task Start_WhenSessionLeavesForeground_ShouldDetectItWithoutAnyRequest()
    {
        var activity = new FakeClientSessionActivity();
        var deactivated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var gate = new ClientSessionGate(
            activity,
            () =>
            {
                _ = deactivated.TrySetResult();
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(10));
        gate.Start();

        activity.Active = false;

        await deactivated.Task.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task RefreshAsync_WhileDeactivationCleanupRuns_ShouldNotReportTheSessionActiveUntilItCompletes()
    {
        var activity = new FakeClientSessionActivity();
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var gate = new ClientSessionGate(activity, async () =>
        {
            _ = cleanupStarted.TrySetResult();
            await finishCleanup.Task;
        });

        activity.Active = false;
        var deactivation = gate.RefreshAsync();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken);
        activity.Active = true;
        var reactivation = gate.RefreshAsync();

        // Keys the cleanup is still releasing must not race input from the returning session.
        Assert.False(reactivation.IsCompleted);
        Assert.False(gate.IsActive);

        _ = finishCleanup.TrySetResult();
        Assert.False(await deactivation.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.True(await reactivation.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.True(gate.IsActive);
    }

    [Fact]
    public async Task RefreshAsync_WhenAnOlderAnswerArrivesLate_ShouldNotOverwriteTheNewerOne()
    {
        using var activity = new SlowFirstQueryActivity();
        await using var gate = new ClientSessionGate(activity, static () => Task.CompletedTask);

        // The first refresh reads "inactive" (the user was away) but answers late; the user is back meanwhile.
        activity.BlockNextQuery(result: false);
        var stale = Task.Run(gate.RefreshAsync, TestContext.Current.CancellationToken);
        Assert.True(activity.QueryEntered.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        var current = Task.Run(gate.RefreshAsync, TestContext.Current.CancellationToken);
        activity.ReleaseQuery();

        Assert.False(await stale.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.True(await current.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, TestContext.Current.CancellationToken));
        Assert.True(gate.IsActive);
    }

    private sealed class SlowFirstQueryActivity : IClientSessionActivity, IDisposable
    {
        private const int NoBlockedQuery = -1;
        private readonly ManualResetEventSlim _release = new();
        private int _blockedResult = NoBlockedQuery;

        public ManualResetEventSlim QueryEntered { get; } = new();

        public string Description => "slow session";

        public void BlockNextQuery(bool result) => Volatile.Write(ref _blockedResult, result ? 1 : 0);

        public void ReleaseQuery() => _release.Set();

        public bool IsActive()
        {
            var blockedResult = Interlocked.Exchange(ref _blockedResult, NoBlockedQuery);
            if (blockedResult is NoBlockedQuery)
            {
                return true;
            }

            QueryEntered.Set();
            _ = _release.Wait(TimeSpan.FromSeconds(5));
            return blockedResult is 1;
        }

        public void Dispose()
        {
            _release.Dispose();
            QueryEntered.Dispose();
        }
    }

    [Fact]
    public void Constructor_WhenPollIntervalIsNotPositive_ShouldThrow()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ClientSessionGate(new FakeClientSessionActivity(), static () => Task.CompletedTask, TimeSpan.Zero));
    }
}
