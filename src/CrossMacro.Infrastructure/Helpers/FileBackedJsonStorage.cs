
namespace CrossMacro.Infrastructure.Helpers;

internal static class FileBackedJsonStorage
{
    public static T? Read<T>(string filePath, JsonTypeInfo<T> typeInfo)
    {
        var json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize(json, typeInfo);
    }

    public static async Task<T?> ReadAsync<T>(string filePath, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(json, typeInfo);
    }

    /// <summary>
    /// Renames a file that could not be parsed so a later save cannot overwrite it.
    /// </summary>
    /// <returns>The path the file was moved to.</returns>
    public static string MoveAsideCorruptFile(string filePath)
    {
        var backupPath = CreateCorruptBackupPath(filePath);
        File.Move(filePath, backupPath);
        return backupPath;
    }

    /// <summary>
    /// Keeps a copy of a file that could not be parsed while leaving it in place, for callers that replace it
    /// atomically afterwards: when the replacement fails the original is still there.
    /// </summary>
    /// <returns>The path the copy was written to.</returns>
    public static string CopyAsideCorruptFile(string filePath)
    {
        var backupPath = CreateCorruptBackupPath(filePath);
        File.Copy(filePath, backupPath);
        return backupPath;
    }

    private static string CreateCorruptBackupPath(string filePath) =>
        $"{filePath}.{DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture)}.corrupt";

    /// <summary>Configuration may hold typed text and secrets: it is created owner-only (0600 in a 0700 directory) on Unix.</summary>
    public const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void Write<T>(string filePath, T value, JsonTypeInfo<T> typeInfo)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        CreatePrivateParentDirectory(filePath);
        AtomicFile.Write(filePath, stream => stream.Write(json), PrivateFileMode);
    }

    public static Task WriteAsync<T>(string filePath, T value, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        CreatePrivateParentDirectory(filePath);
        return AtomicFile.WriteAsync(filePath, stream => stream.WriteAsync(json, cancellationToken).AsTask(), PrivateFileMode, cancellationToken);
    }

    private static void CreatePrivateParentDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            PrivateDirectory.Create(directory);
        }
    }
}
