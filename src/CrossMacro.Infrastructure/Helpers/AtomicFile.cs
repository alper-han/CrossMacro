
namespace CrossMacro.Infrastructure.Helpers;

/// <summary>Writes a file through a temporary sibling so readers never observe a partial file.</summary>
internal static class AtomicFile
{
    /// <param name="unixCreateMode">Permissions the new file is created with on Unix (ignored on Windows); null keeps the umask default.</param>
    public static void Write(string filePath, Action<Stream> write, UnixFileMode? unixCreateMode = null)
    {
        EnsureParentDirectory(filePath);
        var temporaryPath = GetTemporaryPath(filePath);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
            };
            if (unixCreateMode is { } mode && !OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = mode;
            }

            using (var stream = new FileStream(temporaryPath, options))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            Replace(filePath, temporaryPath);
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    /// <param name="unixCreateMode">Permissions the new file is created with on Unix (ignored on Windows); null keeps the umask default.</param>
    public static async Task WriteAsync(string filePath, Func<Stream, Task> write, UnixFileMode? unixCreateMode = null, CancellationToken cancellationToken = default)
    {
        EnsureParentDirectory(filePath);
        var temporaryPath = GetTemporaryPath(filePath);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            };
            if (unixCreateMode is { } mode && !OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = mode;
            }

            var stream = new FileStream(temporaryPath, options);
            await using (stream.ConfigureAwait(false))
            {
                await write(stream).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                RandomAccess.FlushToDisk(stream.SafeFileHandle);
            }

            Replace(filePath, temporaryPath);
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }
    }

    private static string GetTemporaryPath(string filePath) => $"{filePath}.{Guid.NewGuid():N}.tmp";

    private static void Replace(string filePath, string temporaryPath)
    {
        if (File.Exists(filePath))
        {
            File.Replace(temporaryPath, filePath, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temporaryPath, filePath);
        }
    }

    private static void DeleteTemporaryFile(string temporaryPath)
    {
        if (File.Exists(temporaryPath))
        {
            File.Delete(temporaryPath);
        }
    }
}
