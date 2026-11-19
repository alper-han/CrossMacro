using System.Security.Cryptography;
using System.Text;

namespace CrossMacro.Platform.Abstractions.Runtime;

/// <summary>Serializes a synchronous read/modify/replace across processes without locking the file being replaced.</summary>
public sealed class FileUpdateLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _disposed;

    private FileUpdateLock(Mutex mutex) => _mutex = mutex;

    /// <summary>Acquire and dispose on the same thread. No lock is needed for a read-only snapshot.</summary>
    public static FileUpdateLock Acquire(string filePath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(filePath))));
        var options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, "CrossMacro.Update." + key, options);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    throw new IOException("Timed out waiting for another CrossMacro process to finish saving.");
                }
            }
            catch (AbandonedMutexException)
            {
                // The previous writer exited. We own the mutex and will reread the last atomic snapshot.
            }

            var lease = new FileUpdateLock(mutex);
            mutex = null;
            return lease;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            throw new IOException("Could not lock the CrossMacro file for updating.", ex);
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
