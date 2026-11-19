namespace CrossMacro.Daemon.Security;

/// <summary>
/// The slice of the logind login API (<c>sd-login</c>) the daemon uses to bind a client to its session.
/// Implementations may throw <see cref="DllNotFoundException"/> or <see cref="EntryPointNotFoundException"/>
/// when the login library is unavailable.
/// </summary>
internal interface ILogindApi
{
    /// <summary>Whether a login manager is running; without one no process has a session to track.</summary>
    public bool IsLogindRunning { get; }

    /// <summary>The session whose scope contains the process, or <see langword="null"/> when it is not in one.</summary>
    public string? GetSessionOfProcess(int pid);

    /// <summary>The owner of the user slice that contains the process, or <see langword="null"/> when it is in none.</summary>
    public uint? GetUserSliceOwner(int pid);

    /// <summary>The user's primary graphical session, or <see langword="null"/> when the user has none.</summary>
    public string? GetDisplaySession(uint uid);

    /// <summary>
    /// Whether the session is the foreground session of a seat. A session without a seat (SSH, a plain
    /// service login) is never on the physical console, so it counts as not active.
    /// </summary>
    public bool IsSessionActiveOnSeat(string session);
}
