using System.Collections.Concurrent;

namespace CrossMacro.Daemon.Services;

internal sealed class SecurityService : ISecurityService, IAsyncDisposable
{
    /// <summary>
    /// How long a connection waits for another authorization of the same UID. pkcheck answers in
    /// milliseconds for an active local group member, so a short overlap (GUI probes, GUI plus CLI)
    /// passes; a longer wait means an interactive prompt is open, and the connection is rejected.
    /// </summary>
    internal static readonly TimeSpan DefaultSameUidAuthorizationWait = TimeSpan.FromSeconds(2);

    private readonly IRateLimiterService _rateLimiter;
    private readonly ISecurityAuditLogger _auditLogger;
    private readonly IPeerCredentialsProvider _peerCredentials;
    private readonly IPolkitAuthorizationService _polkitAuthorization;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _sameUidAuthorizationWait;

    // One authorization per UID at a time keeps a single group member from occupying every client
    // worker. Entries are only created for UIDs that passed the group check, so the map is bounded
    // by the membership of the crossmacro group and idle semaphores are kept.
    private readonly ConcurrentDictionary<uint, SemaphoreSlim> _authorizationGates = new();

    public SecurityService(
        IRateLimiterService rateLimiter,
        ISecurityAuditLogger auditLogger,
        IPeerCredentialsProvider peerCredentials,
        IPolkitAuthorizationService polkitAuthorization)
        : this(rateLimiter, auditLogger, peerCredentials, polkitAuthorization, TimeProvider.System, DefaultSameUidAuthorizationWait)
    {
    }

    internal SecurityService(
        IRateLimiterService rateLimiter,
        ISecurityAuditLogger auditLogger,
        IPeerCredentialsProvider peerCredentials,
        IPolkitAuthorizationService polkitAuthorization,
        TimeProvider timeProvider,
        TimeSpan sameUidAuthorizationWait)
    {
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _peerCredentials = peerCredentials ?? throw new ArgumentNullException(nameof(peerCredentials));
        _polkitAuthorization = polkitAuthorization ?? throw new ArgumentNullException(nameof(polkitAuthorization));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _sameUidAuthorizationWait = sameUidAuthorizationWait;
    }

    public async Task<(uint Uid, int Pid)?> ValidateConnectionAsync(Socket client, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var creds = _peerCredentials.GetCredentials(client);
        if (creds is null)
        {
            Log.Warning("[Security] Failed to get peer credentials, rejecting connection");
            _auditLogger.LogSecurityViolation(0, 0, "PEER_CRED_FAILED");
            return null;
        }

        var (uid, gid, pid) = creds.Value;

        Log.Information("Client connected: UID={Uid}, GID={Gid}, PID={Pid}", uid, gid, pid);

        if (!await IsPeerAllowedAsync(uid, pid, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        _auditLogger.LogConnectionAttempt(uid, pid, success: true);
        _rateLimiter.RecordSuccess(uid);

        return (uid, pid);
    }

    public void LogDisconnect(uint uid, int pid, TimeSpan duration)
    {
        _auditLogger.LogDisconnect(uid, pid, duration);
        Log.Information("Client disconnected (session: {Duration}s)", duration.TotalSeconds);
    }

    public void LogCaptureStart(uint uid, int pid, bool mouse, bool kb)
    {
        _auditLogger.LogCaptureStart(uid, pid, mouse, kb);
    }

    public void LogCaptureStop(uint uid, int pid)
    {
        _auditLogger.LogCaptureStop(uid, pid);
    }

    public void LogSimulation(uint uid, int pid, ushort type, ushort code, int value)
    {
        _auditLogger.LogSimulation(uid, pid, type, code, value);
    }

    public void LogSessionRejected(uint uid, int pid, string reason)
    {
        _auditLogger.LogSecurityViolation(uid, pid, reason);
    }

    public ValueTask DisposeAsync()
    {
        return _auditLogger.DisposeAsync();
    }

    private async Task<bool> IsPeerAllowedAsync(uint uid, int pid, CancellationToken cancellationToken)
    {
        if (uid == 0)
        {
            Log.Warning("[Security] Root connection rejected (UID=0)");
            _auditLogger.LogConnectionAttempt(uid, pid, success: false, "ROOT_REJECTED");
            return false;
        }

        if (_rateLimiter.IsRateLimited(uid))
        {
            Log.Warning("[Security] UID {Uid} is rate limited", uid);
            _auditLogger.LogRateLimited(uid, pid);
            return false;
        }

        if (!_peerCredentials.IsUserInGroup(uid, DaemonAccessGroup.Name))
        {
            Log.Warning("[Security] UID {Uid} is not in 'crossmacro' group", uid);
            _auditLogger.LogConnectionAttempt(uid, pid, success: false, "NOT_IN_GROUP");
            return false;
        }

        var gate = _authorizationGates.GetOrAdd(uid, static _ => new SemaphoreSlim(1, 1));
        if (!await TryEnterGateAsync(gate, cancellationToken).ConfigureAwait(false))
        {
            Log.Warning("[Security] UID {Uid} still has an authorization in progress, rejecting connection", uid);
            _auditLogger.LogConnectionAttempt(uid, pid, success: false, "AUTH_IN_PROGRESS");
            return false;
        }

        try
        {
            return await IsPolkitAuthorizedAsync(uid, pid, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = gate.Release();
        }
    }

    /// <returns><see langword="false"/> when the gate stayed taken for the whole wait bound.</returns>
    private async Task<bool> TryEnterGateAsync(SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(_sameUidAuthorizationWait, _timeProvider);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await gate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<bool> IsPolkitAuthorizedAsync(uint uid, int pid, CancellationToken cancellationToken)
    {
        bool polkitAuthorized;
        try
        {
            polkitAuthorized = await _polkitAuthorization.IsAuthorizedAsync(uid, pid, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "[Security] Polkit authorization check failed for UID {Uid}", uid);
            _auditLogger.LogConnectionAttempt(uid, pid, success: false, "POLKIT_ERROR");
            return false;
        }

        if (!polkitAuthorized)
        {
            Log.Warning("[Security] Polkit authorization denied for UID {Uid}", uid);
            _auditLogger.LogConnectionAttempt(uid, pid, success: false, "POLKIT_DENIED");
        }

        return polkitAuthorized;
    }
}
