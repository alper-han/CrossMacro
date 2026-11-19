
namespace CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;

internal sealed class GnomeWindowManager(string extensionPath, Func<DBusConnection> createConnection) : IWindowManager, IAsyncDisposable
{
    private LinuxDbusSession? _dbusSession;
    private GnomeTrackerClient? _trackerClient;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public GnomeWindowManager()
        : this(GnomeAllowedClients.ExtensionPath, LinuxDbusTransportBoundary.CreateSessionConnection) { /* Empty */ }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            _ = GnomeAllowedClients.RegisterCurrentExecutable(extensionPath);
            _dbusSession = await LinuxDbusSession.ConnectAsync(createConnection(), ct).ConfigureAwait(false);
            _trackerClient = _dbusSession.CreateGnomeTrackerClient();
            _initialized = true;
        }
        finally
        {
            _ = _initLock.Release();
        }
    }

    private async Task<T> InvokeAsync<T>(Func<GnomeTrackerClient, Task<T>> invoke, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            var client = _trackerClient ?? throw new InvalidOperationException("Tracker client is not initialized.");
            return await invoke(client).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DBusExceptionBase ex)
        {
            throw new IOException($"GNOME Shell tracker request failed: {ex.Message}", ex);
        }
    }

    public async Task<WindowInfo?> GetActiveWindowAsync(CancellationToken cancellationToken = default)
    {
        var json = await InvokeAsync(static client => client.GetActiveWindowAsync(), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        var win = JsonSerializer.Deserialize(json, GnomeJsonContext.Default.WindowInfo);
        return win is not null ? win with { ProcessName = Helpers.ProcessHelper.GetProcessName(win.Pid) } : null;
    }

    public async Task<IReadOnlyList<WindowInfo>> GetWindowsAsync(CancellationToken cancellationToken = default)
    {
        var json = await InvokeAsync(static client => client.GetWindowsAsync(), cancellationToken).ConfigureAwait(false);
        var list = JsonSerializer.Deserialize(json, GnomeJsonContext.Default.WindowInfoArray)
            ?? throw new InvalidDataException("The GNOME Shell tracker returned no window list.");
        return list.Select(static w => w with { ProcessName = Helpers.ProcessHelper.GetProcessName(w.Pid) }).ToArray();
    }

    public Task<bool> FocusWindowByAddressAsync(string address, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.FocusWindowAsync(address), cancellationToken);

    public async Task<bool> FocusWindowByTitleAsync(string titleSubstring, CancellationToken cancellationToken = default)
    {
        var list = await GetWindowsAsync(cancellationToken).ConfigureAwait(false);
        var match = list.FirstOrDefault(w => w.Title.Contains(titleSubstring, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            return await FocusWindowByAddressAsync(match.Address, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    public async Task<bool> FocusWindowByClassAsync(string classSubstring, CancellationToken cancellationToken = default)
    {
        var list = await GetWindowsAsync(cancellationToken).ConfigureAwait(false);
        var match = list.FirstOrDefault(w => w.Class.Contains(classSubstring, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            return await FocusWindowByAddressAsync(match.Address, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    public Task<bool> CloseWindowByAddressAsync(string address, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.CloseWindowAsync(address), cancellationToken);

    public async Task<bool> CloseWindowByTitleAsync(string titleSubstring, CancellationToken cancellationToken = default)
    {
        var list = await GetWindowsAsync(cancellationToken).ConfigureAwait(false);
        var match = list.FirstOrDefault(w => w.Title.Contains(titleSubstring, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            return await CloseWindowByAddressAsync(match.Address, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    public Task<bool> MoveActiveWindowAsync(int x, int y, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.MoveActiveWindowAsync(x, y), cancellationToken);

    public Task<bool> ResizeActiveWindowAsync(int width, int height, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.ResizeActiveWindowAsync(width, height), cancellationToken);

    public Task<bool> FullscreenActiveWindowAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(static client => client.FullscreenActiveWindowAsync(), cancellationToken);

    public Task<bool> MaximizeActiveWindowAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(static client => client.MaximizeActiveWindowAsync(), cancellationToken);

    public Task<bool> FloatActiveWindowAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(true); // GNOME is floating by default
    }

    public Task<bool> CenterActiveWindowAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(static client => client.CenterActiveWindowAsync(), cancellationToken);

    public async Task<string?> GetActiveWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        var ws = await InvokeAsync(static client => client.GetActiveWorkspaceAsync(), cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(ws) ? null : ws;
    }

    public Task<bool> SwitchWorkspaceAsync(string workspace, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.SwitchWorkspaceAsync(workspace), cancellationToken);

    public Task<bool> MoveActiveWindowToWorkspaceAsync(string workspace, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.MoveActiveWindowToWorkspaceAsync(workspace), cancellationToken);

    public Task<bool> MoveWindowToWorkspaceByAddressAsync(string address, string workspace, CancellationToken cancellationToken = default)
        => InvokeAsync(client => client.MoveWindowToWorkspaceByAddressAsync(address, workspace), cancellationToken);

    public ValueTask DisposeAsync()
    {
        _dbusSession?.Dispose();
        _initLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
