
namespace CrossMacro.Daemon.Services.Sessions;

/// <summary>
/// The login session a daemon client belongs to, as far as the daemon needs to know it: whether the
/// session may drive the physical input devices right now.
/// </summary>
internal interface IClientSessionActivity
{
    /// <summary>Identifies the session in logs.</summary>
    public string Description { get; }

    /// <summary>
    /// Returns <see langword="true"/> while the session is the foreground session of a seat. Polled a few
    /// times per second, so it must stay cheap. A throwing implementation is treated as inactive.
    /// </summary>
    public bool IsActive();
}
