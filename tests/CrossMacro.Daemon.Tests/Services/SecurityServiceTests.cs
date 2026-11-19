using System.Threading.Channels;

namespace CrossMacro.Daemon.Tests.Services;

public sealed class SecurityServiceTests
{
    [Fact]
    public async Task ValidateConnectionAsync_WhenPeerCredentialsMissing_ShouldRejectAndLogViolation()
    {
        using var socket = CreateSocket();
        var rateLimiter = new FakeRateLimiterService();
        var auditLogger = new FakeAuditLogger();
        var peerCredentials = new FakePeerCredentialsProvider { Credentials = null };
        var polkit = new FakePolkitAuthorizationService { IsAuthorized = true };
        var service = new SecurityService(rateLimiter, auditLogger, peerCredentials, polkit);

        var result = await service.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        Assert.Contains("PEER_CRED_FAILED", auditLogger.SecurityViolations, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenRootUser_ShouldReject()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 0, Gid: 0, Pid: 123),
            inGroup: true,
            isAuthorized: true);

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        Assert.Contains(
            service.AuditLogger.ConnectionAttempts,
            x => !x.Success && x.Reason is "ROOT_REJECTED");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenRateLimited_ShouldReject()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: true,
            isAuthorized: true,
            isRateLimited: true);

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        _ = Assert.Single(service.AuditLogger.RateLimitedEvents);
        Assert.Equal([1000u], service.RateLimiter.IsRateLimitedCalls);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenOnlyOneUidIsRateLimited_ShouldApplyRateLimitPerUid()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var rateLimiter = new FakeRateLimiterService();
        _ = rateLimiter.RateLimitedUids.Add(1000);
        var auditLogger = new FakeAuditLogger();
        var peerCredentials = new SequencePeerCredentialsProvider(
            (Uid: 1000, Gid: 1000, Pid: 123),
            (Uid: 1001, Gid: 1001, Pid: 456));
        var polkit = new SequencePolkitAuthorizationService(true);
        var service = new SecurityService(rateLimiter, auditLogger, peerCredentials, polkit);

        var rateLimitedResult = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var allowedResult = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Null(rateLimitedResult);
        Assert.Equal((1001u, 456), allowedResult);
        Assert.Equal([1000u, 1001u], rateLimiter.IsRateLimitedCalls);
        _ = Assert.Single(auditLogger.RateLimitedEvents, x => x.Uid is 1000u && x.Pid is 123);
        Assert.Equal(1, polkit.CallCount);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenNotInCrossmacroGroup_ShouldReject()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: false,
            isAuthorized: true);

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        Assert.Contains(
            service.AuditLogger.ConnectionAttempts,
            x => !x.Success && x.Reason is "NOT_IN_GROUP");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenPolkitDenied_ShouldReject()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: true,
            isAuthorized: false);

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        Assert.Contains(
            service.AuditLogger.ConnectionAttempts,
            x => !x.Success && x.Reason is "POLKIT_DENIED");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenPolkitThrows_ShouldRejectFailClosed()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: true,
            isAuthorized: true,
            polkitException: new TimeoutException("polkit timeout"));

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Null(result);
        Assert.Contains(
            service.AuditLogger.ConnectionAttempts,
            x => !x.Success && x.Reason is "POLKIT_ERROR");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenAllChecksPass_ShouldReturnIdentityAndRecordSuccess()
    {
        using var socket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1001, Gid: 1001, Pid: 456),
            inGroup: true,
            isAuthorized: true);

        var result = await service.SecurityService.ValidateConnectionAsync(socket, CancellationToken.None);

        Assert.Equal((1001u, 456), result);
        Assert.Equal(1001u, service.RateLimiter.RecordSuccessUid);
        Assert.Contains(
            service.AuditLogger.ConnectionAttempts,
            x => x is { Uid: 1001, Pid: 456, Success: true });
    }

    [Fact]
    public void LogSimulation_ForwardsToAuditLogger()
    {
        var service = CreateService(
            credentials: (Uid: 1001, Gid: 1001, Pid: 456),
            inGroup: true,
            isAuthorized: true);

        service.SecurityService.LogSimulation(uid: 1001, pid: 456, type: 1, code: 2, value: 3);

        Assert.Equal(
            [(1001u, 456, (ushort)1, (ushort)2, 3)],
            service.AuditLogger.SimulationEvents);
    }


    [Fact]
    public async Task ValidateConnectionAsync_WhenSameProcessReconnects_ShouldAskPolkitForEveryConnection()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: true,
            isAuthorized: true);

        var first = await service.SecurityService.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var second = await service.SecurityService.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Equal((1000u, 123), first);
        Assert.Equal((1000u, 123), second);
        Assert.Equal(2, service.Polkit.CallCount);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenAnotherProcessOfSameUidConnects_ShouldNotInheritAuthorization()
    {
        using var authorizedSocket = CreateSocket();
        using var otherProcessSocket = CreateSocket();
        var peerCredentials = new SequencePeerCredentialsProvider(
            (Uid: 1000, Gid: 1000, Pid: 123),
            (Uid: 1000, Gid: 1000, Pid: 456));
        var polkit = new SequencePolkitAuthorizationService(true, false);
        var auditLogger = new FakeAuditLogger();
        var service = new SecurityService(new FakeRateLimiterService(), auditLogger, peerCredentials, polkit);

        var authorized = await service.ValidateConnectionAsync(authorizedSocket, CancellationToken.None);
        var otherProcess = await service.ValidateConnectionAsync(otherProcessSocket, CancellationToken.None);

        Assert.Equal((1000u, 123), authorized);
        Assert.Null(otherProcess);
        Assert.Equal([(1000u, 123), (1000u, 456)], polkit.Requests);
        Assert.Contains(
            auditLogger.ConnectionAttempts,
            x => !x.Success && x.Pid is 456 && x.Reason is "POLKIT_DENIED");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenDifferentUidConnects_ShouldAskPolkitForThatUid()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var peerCredentials = new SequencePeerCredentialsProvider(
            (Uid: 1000, Gid: 1000, Pid: 123),
            (Uid: 1001, Gid: 1001, Pid: 456));
        var polkit = new SequencePolkitAuthorizationService(true, true);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            peerCredentials,
            polkit);

        var first = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Equal((1000u, 123), first);
        Assert.Equal((1001u, 456), second);
        Assert.Equal([(1000u, 123), (1001u, 456)], polkit.Requests);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenGroupMembershipIsRevoked_ShouldRejectWithoutAskingPolkit()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var rateLimiter = new FakeRateLimiterService();
        var auditLogger = new FakeAuditLogger();
        var peerCredentials = new MutablePeerCredentialsProvider
        {
            Credentials = (Uid: 1000, Gid: 1000, Pid: 123),
            IsUserInGroupResult = true,
        };
        var polkit = new SequencePolkitAuthorizationService(true);
        var service = new SecurityService(rateLimiter, auditLogger, peerCredentials, polkit);

        var first = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        peerCredentials.IsUserInGroupResult = false;
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Equal((1000u, 123), first);
        Assert.Null(second);
        Assert.Equal(1, polkit.CallCount);
        Assert.Contains(
            auditLogger.ConnectionAttempts,
            x => !x.Success && x.Reason is "NOT_IN_GROUP");
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenPolkitDeniesFirstConnection_ShouldCheckLaterConnectionIndependently()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var polkit = new SequencePolkitAuthorizationService(false, true);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new MutablePeerCredentialsProvider
            {
                Credentials = (Uid: 1000, Gid: 1000, Pid: 123),
                IsUserInGroupResult = true,
            },
            polkit);

        var first = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Null(first);
        Assert.Equal((1000u, 123), second);
        Assert.Equal(2, polkit.CallCount);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenPolkitThrowsForFirstConnection_ShouldCheckLaterConnectionIndependently()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var polkit = new SequencePolkitAuthorizationService(new TimeoutException("polkit timeout"), true);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new MutablePeerCredentialsProvider
            {
                Credentials = (Uid: 1000, Gid: 1000, Pid: 123),
                IsUserInGroupResult = true,
            },
            polkit);

        var first = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Null(first);
        Assert.Equal((1000u, 123), second);
        Assert.Equal(2, polkit.CallCount);
    }

    [Fact]
    public async Task DisposeAsync_WhenAuditLoggerSupportsAsyncDisposal_ShouldAwaitAuditLogger()
    {
        var service = CreateService(
            credentials: (Uid: 1000, Gid: 1000, Pid: 123),
            inGroup: true,
            isAuthorized: true);

        await service.SecurityService.DisposeAsync();

        Assert.Equal(1, service.AuditLogger.DisposeAsyncCalls);
        Assert.Equal(0, service.AuditLogger.DisposeCalls);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenSameUidOverlapsAFastAuthorization_ShouldAuthorizeBoth()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var time = new ManualTimeProvider();
        var polkit = new BlockingPolkitAuthorizationService(blockedUid: 1000);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1000, 1000, 456)),
            polkit,
            time,
            SecurityService.DefaultSameUidAuthorizationWait);

        var first = service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        await BoundedAsync(polkit.BlockedCallStarted.Task);
        var second = service.ValidateConnectionAsync(secondSocket, CancellationToken.None);
        _ = await time.NextTimerAsync(); // first call's wait timer
        _ = await time.NextTimerAsync(); // second call is now waiting for the gate
        Assert.False(second.IsCompleted);

        polkit.ReleaseBlockedCall();

        Assert.Equal((1000u, 123), await BoundedAsync(first));
        Assert.Equal((1000u, 456), await BoundedAsync(second));
        Assert.Equal(2, polkit.CallCount);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenSameUidStaysBlockedBeyondTheBound_ShouldRejectAndAudit()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var time = new ManualTimeProvider();
        var auditLogger = new FakeAuditLogger();
        var polkit = new BlockingPolkitAuthorizationService(blockedUid: 1000);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            auditLogger,
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1000, 1000, 456)),
            polkit,
            time,
            SecurityService.DefaultSameUidAuthorizationWait);

        var first = service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        await BoundedAsync(polkit.BlockedCallStarted.Task);
        _ = await time.NextTimerAsync();
        var second = service.ValidateConnectionAsync(secondSocket, CancellationToken.None);
        var secondTimer = await time.NextTimerAsync();

        Assert.Equal(SecurityService.DefaultSameUidAuthorizationWait, secondTimer.DueTime);
        Assert.False(second.IsCompleted);

        secondTimer.Fire();

        Assert.Null(await BoundedAsync(second));
        Assert.False(first.IsCompleted);
        Assert.Equal(1, polkit.CallCount);
        Assert.Contains(auditLogger.ConnectionAttempts, x => !x.Success && x.Uid is 1000u && x.Pid is 456 && x.Reason is "AUTH_IN_PROGRESS");

        polkit.ReleaseBlockedCall();
        Assert.Equal((1000u, 123), await BoundedAsync(first));
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenAnotherUidIsAuthorizing_ShouldStillAuthorize()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var polkit = new BlockingPolkitAuthorizationService(blockedUid: 1000);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1001, 1001, 456)),
            polkit);

        var first = service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        await BoundedAsync(polkit.BlockedCallStarted.Task);

        var second = await BoundedAsync(service.ValidateConnectionAsync(secondSocket, CancellationToken.None));

        Assert.Equal((1001u, 456), second);

        polkit.ReleaseBlockedCall();
        Assert.Equal((1000u, 123), await first);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidateConnectionAsync_AfterAuthorizationFinishes_ShouldAllowNextConnectionOfSameUid(bool firstThrows)
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        var polkit = new SequencePolkitAuthorizationService(
            firstThrows ? new TimeoutException("polkit timeout") : (object)false,
            true);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1000, 1000, 456)),
            polkit);

        var first = await service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Null(first);
        Assert.Equal((1000u, 456), second);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenAuthorizationIsCanceled_ShouldReleaseTheUidGate()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        using var cts = new CancellationTokenSource();
        var polkit = new BlockingPolkitAuthorizationService(blockedUid: 1000);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1000, 1000, 456)),
            polkit);

        var first = service.ValidateConnectionAsync(firstSocket, cts.Token);
        await BoundedAsync(polkit.BlockedCallStarted.Task);
        await cts.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        polkit.ReleaseBlockedCall();
        var second = await service.ValidateConnectionAsync(secondSocket, CancellationToken.None);

        Assert.Equal((1000u, 456), second);
    }

    [Fact]
    public async Task ValidateConnectionAsync_WhenCanceledWhileWaitingForTheUidGate_ShouldThrowAndKeepTheGateIntact()
    {
        using var firstSocket = CreateSocket();
        using var secondSocket = CreateSocket();
        using var thirdSocket = CreateSocket();
        using var cts = new CancellationTokenSource();
        var time = new ManualTimeProvider();
        var polkit = new BlockingPolkitAuthorizationService(blockedUid: 1000);
        var service = new SecurityService(
            new FakeRateLimiterService(),
            new FakeAuditLogger(),
            new SequencePeerCredentialsProvider((1000, 1000, 123), (1000, 1000, 456), (1000, 1000, 789)),
            polkit,
            time,
            SecurityService.DefaultSameUidAuthorizationWait);

        var first = service.ValidateConnectionAsync(firstSocket, CancellationToken.None);
        await BoundedAsync(polkit.BlockedCallStarted.Task);
        _ = await time.NextTimerAsync();
        var second = service.ValidateConnectionAsync(secondSocket, cts.Token);
        _ = await time.NextTimerAsync();
        await cts.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        polkit.ReleaseBlockedCall();
        Assert.Equal((1000u, 123), await BoundedAsync(first));
        Assert.Equal((1000u, 789), await BoundedAsync(service.ValidateConnectionAsync(thirdSocket, CancellationToken.None)));
    }

    private static Socket CreateSocket() =>
        new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    private static Task BoundedAsync(Task task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.Current.CancellationToken);

    private static Task<T> BoundedAsync<T>(Task<T> task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.Current.CancellationToken);

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly Channel<ManualTimer> _timers = Channel.CreateUnbounded<ManualTimer>();

        public async Task<ManualTimer> NextTimerAsync() =>
            await _timers.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, TestContext.Current.CancellationToken);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, dueTime);
            _ = _timers.Writer.TryWrite(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        public TimeSpan DueTime { get; } = dueTime;

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static (SecurityService SecurityService, FakeRateLimiterService RateLimiter, FakeAuditLogger AuditLogger, FakePolkitAuthorizationService Polkit) CreateService(
        (uint Uid, uint Gid, int Pid)? credentials,
        bool inGroup,
        bool isAuthorized,
        bool isRateLimited = false,
        Exception? polkitException = null)
    {
        var rateLimiter = new FakeRateLimiterService { IsRateLimitedResult = isRateLimited };
        var auditLogger = new FakeAuditLogger();
        var peerCredentials = new FakePeerCredentialsProvider
        {
            Credentials = credentials,
            IsUserInGroupResult = inGroup,
        };
        var polkit = new FakePolkitAuthorizationService
        {
            IsAuthorized = isAuthorized,
            Exception = polkitException,
        };

        return (new SecurityService(rateLimiter, auditLogger, peerCredentials, polkit), rateLimiter, auditLogger, polkit);
    }

    private sealed class FakeRateLimiterService : IRateLimiterService
    {
        public bool IsRateLimitedResult { get; init; }
        public HashSet<uint> RateLimitedUids { get; } = [];
        public List<uint> IsRateLimitedCalls { get; } = [];
        public uint? RecordSuccessUid { get; private set; }

        public bool IsRateLimited(uint uid)
        {
            IsRateLimitedCalls.Add(uid);
            return IsRateLimitedResult || RateLimitedUids.Contains(uid);
        }

        public void RecordSuccess(uint uid)
        {
            RecordSuccessUid = uid;
        }
    }

    private sealed class FakeAuditLogger : ISecurityAuditLogger
    {
        public List<string> SecurityViolations { get; } = [];
        public List<(uint Uid, int Pid)> RateLimitedEvents { get; } = [];
        public List<(uint Uid, int Pid, bool Success, string? Reason)> ConnectionAttempts { get; } = [];
        public List<(uint Uid, int Pid, ushort Type, ushort Code, int Value)> SimulationEvents { get; } = [];
        public int DisposeCalls { get; private set; }
        public int DisposeAsyncCalls { get; private set; }

        public void LogConnectionAttempt(uint uid, int pid, bool success, string? reason = null)
        {
            ConnectionAttempts.Add((uid, pid, success, reason));
        }

        public void LogSecurityViolation(uint uid, int pid, string violation)
        {
            SecurityViolations.Add(violation);
        }

        public void LogRateLimited(uint uid, int pid)
        {
            RateLimitedEvents.Add((uid, pid));
        }

        public void LogDisconnect(uint uid, int pid, TimeSpan duration)
        {
        }

        public void LogCaptureStart(uint uid, int pid, bool mouse, bool keyboard)
        {
        }

        public void LogCaptureStop(uint uid, int pid)
        {
        }

        public void LogSimulation(uint uid, int pid, ushort type, ushort code, int value)
        {
            SimulationEvents.Add((uid, pid, type, code, value));
        }

        public void Dispose()
        {
            DisposeCalls++;
        }

        public ValueTask DisposeAsync()
        {
            DisposeAsyncCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakePeerCredentialsProvider : IPeerCredentialsProvider
    {
        public (uint Uid, uint Gid, int Pid)? Credentials { get; init; }
        public bool IsUserInGroupResult { get; init; }

        public (uint Uid, uint Gid, int Pid)? GetCredentials(Socket socket) => Credentials;

        public bool IsUserInGroup(uint uid, string groupName) => IsUserInGroupResult;
    }

    private sealed class MutablePeerCredentialsProvider : IPeerCredentialsProvider
    {
        public (uint Uid, uint Gid, int Pid)? Credentials { get; set; }
        public bool IsUserInGroupResult { get; set; }
        public int IsUserInGroupCallCount { get; private set; }

        public (uint Uid, uint Gid, int Pid)? GetCredentials(Socket socket) => Credentials;

        public bool IsUserInGroup(uint uid, string groupName)
        {
            IsUserInGroupCallCount++;
            return IsUserInGroupResult;
        }
    }

    private sealed class SequencePeerCredentialsProvider(params (uint Uid, uint Gid, int Pid)[] credentials) : IPeerCredentialsProvider
    {
        private readonly Queue<(uint Uid, uint Gid, int Pid)> _credentials = new Queue<(uint Uid, uint Gid, int Pid)>(credentials);

        public (uint Uid, uint Gid, int Pid)? GetCredentials(Socket socket)
        {
            Assert.NotEmpty(_credentials);
            return _credentials.Dequeue();
        }

        public bool IsUserInGroup(uint uid, string groupName) => true;
    }

    private sealed class FakePolkitAuthorizationService : IPolkitAuthorizationService
    {
        public bool IsAuthorized { get; set; }
        public Exception? Exception { get; init; }
        public int CallCount { get; private set; }

        public Task<bool> IsAuthorizedAsync(uint uid, int pid, CancellationToken cancellationToken = default)
        {
            CallCount++;

            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(IsAuthorized);
        }
    }

    private sealed class SequencePolkitAuthorizationService(params object[] results) : IPolkitAuthorizationService
    {
        private readonly Queue<object> _results = new Queue<object>(results);

        public int CallCount => Requests.Count;

        public List<(uint Uid, int Pid)> Requests { get; } = [];

        public Task<bool> IsAuthorizedAsync(uint uid, int pid, CancellationToken cancellationToken = default)
        {
            Requests.Add((uid, pid));
            Assert.NotEmpty(_results);

            var next = _results.Dequeue();
            return next switch
            {
                Exception exception => throw exception,
                bool isAuthorized => Task.FromResult(isAuthorized),
                _ => throw new InvalidOperationException($"Unsupported polkit result type: {next.GetType().FullName}"),
            };
        }
    }

    private sealed class BlockingPolkitAuthorizationService(uint blockedUid) : IPolkitAuthorizationService
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public TaskCompletionSource BlockedCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CallCount => Volatile.Read(ref _callCount);

        public void ReleaseBlockedCall() => _release.TrySetResult();

        public async Task<bool> IsAuthorizedAsync(uint uid, int pid, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _callCount);
            if (uid == blockedUid)
            {
                BlockedCallStarted.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }

            return true;
        }
    }
}
