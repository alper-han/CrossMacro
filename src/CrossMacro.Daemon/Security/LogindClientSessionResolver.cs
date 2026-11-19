using CrossMacro.Daemon.Services.Sessions;

namespace CrossMacro.Daemon.Security;

/// <summary>
/// Binds a client to its logind session. A client only drives the physical input devices while that
/// session is the foreground session of a seat.
/// <list type="bullet">
/// <item>Without a running login manager there are no sessions to compare, so the client is always served.
/// This keeps the daemon usable in containers and on systems that run no logind.</item>
/// <item>With a login manager, a client that cannot be tied to a session is refused: serving it would
/// bypass the check this class exists for.</item>
/// <item>A process started by the user's service manager (<c>systemd --user</c>, which launches most desktop
/// applications) sits in the user slice, not in a session scope. It is bound to the user's primary graphical
/// session instead.</item>
/// </list>
/// </summary>
internal sealed class LogindClientSessionResolver(ILogindApi logind) : IClientSessionActivityResolver
{
    private readonly ILogindApi _logind = logind ?? throw new ArgumentNullException(nameof(logind));

    public IClientSessionActivity? Resolve(uint uid, int pid)
    {
        try
        {
            if (!_logind.IsLogindRunning)
            {
                Log.Information("[SessionGate] No login manager is running; client PID {Pid} is not tied to a session", pid);
                return NoLoginManagerActivity.Instance;
            }

            var session = _logind.GetSessionOfProcess(pid) ?? GetDisplaySessionOfUserProcess(uid, pid);
            if (session is null)
            {
                Log.Warning(
                    "[SessionGate] Refusing client PID {Pid} (UID={Uid}): it does not belong to a login session",
                    pid,
                    uid);
                return null;
            }

            return new LogindSessionActivity(_logind, session);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warning(
                ex,
                "[SessionGate] Refusing client PID {Pid}: a login manager is running but libsystemd (sd-login) is unavailable",
                pid);
            return null;
        }
    }

    private string? GetDisplaySessionOfUserProcess(uint uid, int pid) =>
        _logind.GetUserSliceOwner(pid) == uid ? _logind.GetDisplaySession(uid) : null;

    private sealed class LogindSessionActivity(ILogindApi logind, string session) : IClientSessionActivity
    {
        public string Description { get; } = "logind session " + session;

        public bool IsActive() => logind.IsSessionActiveOnSeat(session);
    }

    private sealed class NoLoginManagerActivity : IClientSessionActivity
    {
        public static NoLoginManagerActivity Instance { get; } = new();

        public string Description => "no login manager";

        public bool IsActive() => true;
    }
}
