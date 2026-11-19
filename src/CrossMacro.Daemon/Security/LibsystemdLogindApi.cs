using System.Runtime.InteropServices;

namespace CrossMacro.Daemon.Security;

/// <summary>
/// <c>sd-login</c> from libsystemd through source-generated P/Invokes, which keeps the daemon Native AOT
/// compatible. The strings libsystemd returns are allocated with <c>malloc</c> and owned by the caller.
/// </summary>
internal sealed partial class LibsystemdLogindApi : ILogindApi
{
    private const string LibSystemd = "libsystemd.so.0";

    // logind creates this directory on startup; sd_seat_get_active() and friends depend on it as well.
    private const string LogindSeatsDirectory = "/run/systemd/seats";

    public bool IsLogindRunning => Directory.Exists(LogindSeatsDirectory);

    public string? GetSessionOfProcess(int pid)
    {
        var result = GetPidSession(pid, out var session);
        return TakeString(result, session);
    }

    public uint? GetUserSliceOwner(int pid) =>
        GetPidOwnerUid(pid, out var uid) >= 0 ? uid : null;

    public string? GetDisplaySession(uint uid)
    {
        var result = GetUidDisplay(uid, out var session);
        return TakeString(result, session);
    }

    public bool IsSessionActiveOnSeat(string session)
    {
        var seatResult = GetSessionSeat(session, out var seat);
        if (seatResult < 0)
        {
            return false;
        }

        Marshal.FreeHGlobal(seat);
        return IsSessionActive(session) > 0;
    }

    private static string? TakeString(int result, nint pointer)
    {
        if (result < 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(pointer);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    [LibraryImport(LibSystemd, EntryPoint = "sd_pid_get_session")]
    private static partial int GetPidSession(int pid, out nint session);

    [LibraryImport(LibSystemd, EntryPoint = "sd_pid_get_owner_uid")]
    private static partial int GetPidOwnerUid(int pid, out uint uid);

    [LibraryImport(LibSystemd, EntryPoint = "sd_uid_get_display")]
    private static partial int GetUidDisplay(uint uid, out nint session);

    [LibraryImport(LibSystemd, EntryPoint = "sd_session_get_seat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetSessionSeat(string session, out nint seat);

    [LibraryImport(LibSystemd, EntryPoint = "sd_session_is_active", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int IsSessionActive(string session);
}
