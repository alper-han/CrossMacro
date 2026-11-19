namespace CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;

/// <summary>
/// Maintains the <c>allowed-clients</c> list next to the GNOME Shell extension. The extension only
/// serves D-Bus callers whose <c>/proc/&lt;pid&gt;/exe</c> is listed here (Flatpak builds are
/// recognised by the extension through their app id instead).
/// </summary>
internal static class GnomeAllowedClients
{
    internal const string ExtensionUuid = "crossmacro@zynix.net";
    internal static readonly string ExtensionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".local", "share", "gnome-shell", "extensions", ExtensionUuid);

    internal const string FileName = "allowed-clients";
    internal const int MaxEntries = 8;

    private const string DeletedSuffix = " (deleted)";
    private const string FlatpakInfoPath = "/.flatpak-info";
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // Window-only commands use the installed extension without installing or enabling it.
    internal static bool RegisterCurrentExecutable(string extensionPath)
    {
        var executable = ResolveCurrentExecutable();
        if (executable is null)
        {
            return false;
        }

        if (!Directory.Exists(extensionPath))
        {
            throw new DirectoryNotFoundException("The CrossMacro GNOME Shell extension is not installed.");
        }

        return Register(Path.Combine(extensionPath, FileName), executable);
    }

    /// <summary>
    /// Canonical path of the running executable as GNOME Shell sees it, or <c>null</c> inside a
    /// Flatpak sandbox where the path is meaningless on the host.
    /// </summary>
    internal static string? ResolveCurrentExecutable()
    {
        if (File.Exists(FlatpakInfoPath))
        {
            return null;
        }

        var resolved = File.ResolveLinkTarget("/proc/self/exe", returnFinalTarget: true)?.FullName
            ?? Environment.ProcessPath;
        return resolved is null ? null : NormalizeExecutablePath(resolved);
    }

    /// <summary>
    /// Adds <paramref name="executablePath"/> to the list at <paramref name="filePath"/>, keeping the
    /// <see cref="MaxEntries"/> most recently added paths. Returns <c>true</c> when the content changed.
    /// </summary>
    internal static bool Register(string filePath, string executablePath)
    {
        var executable = NormalizeExecutablePath(executablePath);
        if (!IsValidEntry(executable))
        {
            return false;
        }

        using var writeLock = FileUpdateLock.Acquire(filePath);
        var entries = ReadEntries(filePath);
        if (entries.Contains(executable, StringComparer.Ordinal))
        {
            EnsurePrivateMode(filePath);
            return false;
        }

        entries.Add(executable);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(0, entries.Count - MaxEntries);
        }

        WriteAtomically(filePath, string.Concat(entries.Select(static entry => entry + "\n")));
        return true;
    }

    private static List<string> ReadEntries(string filePath)
    {
        var entries = new List<string>();
        if (!File.Exists(filePath))
        {
            return entries;
        }

        foreach (var line in File.ReadAllLines(filePath))
        {
            var entry = NormalizeExecutablePath(line.Trim());
            if (IsValidEntry(entry) && !entries.Contains(entry, StringComparer.Ordinal))
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    private static string NormalizeExecutablePath(string path)
        => path.EndsWith(DeletedSuffix, StringComparison.Ordinal) ? path[..^DeletedSuffix.Length] : path;

    private static bool IsValidEntry(string path)
        => path.StartsWith('/') && path.IndexOfAny(['\n', '\r']) < 0;

    private static void EnsurePrivateMode(string filePath)
    {
        if (File.GetUnixFileMode(filePath) != PrivateFileMode)
        {
            File.SetUnixFileMode(filePath, PrivateFileMode);
        }
    }

    private static void WriteAtomically(string filePath, string content)
    {
        var temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = PrivateFileMode,
            }))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
            }

            // Created with 0600 from the start, so the list is never readable by others, even briefly.
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }
}
