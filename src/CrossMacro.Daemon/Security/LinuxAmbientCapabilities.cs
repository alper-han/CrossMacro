using System.Runtime.InteropServices;

namespace CrossMacro.Daemon.Security;

internal sealed partial class LinuxAmbientCapabilities : IAmbientCapabilities
{
    private const int PrCapAmbient = 47;
    private const int PrCapAmbientClearAll = 4;

    public bool TryClearAll(out int errno)
    {
        if (prctl(PrCapAmbient, PrCapAmbientClearAll, 0, 0, 0) is 0)
        {
            errno = 0;
            return true;
        }

        errno = Marshal.GetLastPInvokeError();
        return false;
    }

    // prctl is variadic in C; every argument here is an integer, which the non-variadic call convention matches on x86-64 and arm64 Linux.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int prctl(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);
}
