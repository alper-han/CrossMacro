namespace CrossMacro.Daemon.Security;

internal static class DaemonProcessHardening
{
    /// <summary>
    /// Empties the ambient capability set so that child processes (pkcheck) do not inherit
    /// CAP_DAC_READ_SEARCH across execve. The daemon's own permitted and effective sets are untouched:
    /// systemd already applied the ambient set at exec, and clearing it only affects later execve calls.
    /// Must run before any child process is started. Failure is logged and never fatal.
    /// </summary>
    public static bool TryClearAmbientCapabilities(IAmbientCapabilities capabilities)
    {
        try
        {
            if (capabilities.TryClearAll(out var errno))
            {
                Log.Information("[Hardening] Ambient capability set cleared; child processes start without inherited capabilities");
                return true;
            }

            Log.Warning("[Hardening] Could not clear the ambient capability set (errno {Errno}); child processes may inherit capabilities", errno);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "[Hardening] Could not clear the ambient capability set; child processes may inherit capabilities");
        }

        return false;
    }
}
