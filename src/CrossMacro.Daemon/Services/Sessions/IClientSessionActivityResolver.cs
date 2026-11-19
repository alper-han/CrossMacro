
namespace CrossMacro.Daemon.Services.Sessions;

/// <summary>
/// Resolves the session of a freshly authorized client. Authorization at connect time alone is not
/// enough: the daemon owns the machine's input devices, and the client stays connected across user
/// switches and logouts of its own session.
/// </summary>
internal interface IClientSessionActivityResolver
{
    /// <summary>
    /// Returns the activity of the client's session, or <see langword="null"/> when the client must not be served
    /// because its session cannot be determined. Implementations log the reason.
    /// </summary>
    public IClientSessionActivity? Resolve(uint uid, int pid);
}
