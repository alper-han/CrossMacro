namespace CrossMacro.Infrastructure.Helpers;

/// <summary>
/// Directories that hold CrossMacro's own user data (configuration, logs, profiles). Unix creates them owner-only so
/// other local users cannot read typed text, hotkeys or logs; Windows keeps the inherited per-user ACL.
/// Only ever pass directories CrossMacro owns: never a user-chosen macro folder or the home directory.
/// </summary>
internal static class PrivateDirectory
{
    public const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode GroupAndOtherBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Creates the directory and any missing parents owner-only; an existing directory is left untouched.</summary>
    public static void Create(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(path);
            return;
        }

        // The mode passed to CreateDirectory only applies to the last directory, so create the missing parents one by one.
        var missing = new Stack<string>();
        for (var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
             !string.IsNullOrEmpty(current) && !Directory.Exists(current);
             current = Path.GetDirectoryName(current))
        {
            missing.Push(current);
        }

        foreach (var directory in missing)
        {
            _ = Directory.CreateDirectory(directory, Mode);
        }
    }

    /// <summary>
    /// Creates the directory owner-only, or removes group/other access from one that already exists
    /// (it may predate this protection and have been created with the default umask).
    /// A directory that cannot be tightened, for instance because another user owns it, is left as it is.
    /// </summary>
    public static void Ensure(string path)
    {
        Create(path);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var current = File.GetUnixFileMode(path);
            if ((current & GroupAndOtherBits) is not UnixFileMode.None)
            {
                File.SetUnixFileMode(path, Mode);
                Log.Information("Restricted permissions of {Path} to owner-only", path);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Log.Warning(ex, "Could not restrict permissions of {Path} to owner-only", path);
        }
    }
}
