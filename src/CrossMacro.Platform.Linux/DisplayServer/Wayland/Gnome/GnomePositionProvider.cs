
namespace CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;

public sealed class GnomePositionProvider :
    IMousePositionProvider,
    IMousePositionChangeSource,
    IExtensionStatusNotifier
{
    // Embedded GNOME Shell Extension files - auto-installed/updated when needed
    private static readonly string EXTENSION_JS = LoadEmbeddedScript("CrossMacro.Platform.Linux.DisplayServer.Wayland.GnomePositionProvider.js");

    private static string LoadEmbeddedScript(string resourceName)
    {
        using var stream = typeof(GnomePositionProvider).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private const string METADATA_JSON = "{\n  \"name\": \"CrossMacro Integration\",\n  \"description\": \"Window management, screen capture, and cursor tracking for CrossMacro\",\n  \"uuid\": \"crossmacro@zynix.net\",\n  \"shell-version\": [ \"45\", \"46\", \"47\", \"48\", \"49\", \"50\", \"51\" ]\n}\n";

    private LinuxDbusSession? _dbusSession;
    private GnomeTrackerClient? _trackerClient;
    private GnomeShellExtensionsClient? _extensionsClient;
    private IDisposable? _positionChangedSubscription;
    private readonly TaskCompletionSource<bool> _initializationTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _lifetimeCancellation;
    private readonly CancellationToken _lifetimeToken;
    private bool _isInitialized;
    private bool _resolutionUnavailableLogged;
    private bool _updatePending;
    private bool _disposed;

    public event EventHandler<ExtensionStatusChangedEventArgs>? ExtensionStatusUpdated;
    public event EventHandler<MousePositionChangedEventArgs>? PositionChanged;

    public ExtensionStatusChangedEventArgs? CurrentExtensionStatus { get; private set; }

    public Task<bool> InitializationTask => _initializationTcs.Task;

    public string ProviderName => "GNOME Shell Extension (DBus)";
    public bool IsSupported { get; private set; }
    internal bool IsTrackerAvailable { get; private set; }

    public GnomePositionProvider()
        : this(LinuxEnvironmentVariables.CaptureCurrentSnapshot()) { /* Empty */ }

    public GnomePositionProvider(LinuxEnvironmentSnapshot environment)
        : this(environment, GnomeAllowedClients.ExtensionPath, LinuxDbusTransportBoundary.CreateSessionConnection) { /* Empty */ }

    internal GnomePositionProvider(LinuxEnvironmentSnapshot environment, string extensionPath, Func<DBusConnection> createConnection)
    {
        _lifetimeCancellation = new CancellationTokenSource();
        _lifetimeToken = _lifetimeCancellation.Token;

        var currentDesktop = environment.CurrentDesktop;
        var session = environment.GdmSession;

        IsSupported = LinuxDisplaySessionClassifier.IsWayland(environment) &&
                      ((currentDesktop?.Contains("GNOME", StringComparison.OrdinalIgnoreCase) ?? false) ||
                       (session?.Contains("gnome", StringComparison.OrdinalIgnoreCase) ?? false));

        if (IsSupported)
        {
            _ = Task.Run(() => InitializeAsync(extensionPath, createConnection, _lifetimeToken), CancellationToken.None);
        }
        else
        {
            _initializationTcs.SetResult(false);
        }
    }

    private async Task EnsureExtensionInstalledAsync(string extensionPath, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extensionJsPath = Path.Combine(extensionPath, "extension.js");
            var metadataJsonPath = Path.Combine(extensionPath, "metadata.json");
            bool jsExisted = File.Exists(extensionJsPath);
            bool wasFreshInstall = !jsExisted || !File.Exists(metadataJsonPath);

            if (wasFreshInstall)
            {
                Log.Information("[GnomePositionProvider] Installing GNOME Shell extension to {Path}", extensionPath);
            }

            _ = Directory.CreateDirectory(extensionPath);

            // The allow-list goes in first: a freshly loaded extension denies every caller that is not on it.
            bool allowListUpdated = GnomeAllowedClients.RegisterCurrentExecutable(extensionPath);
            bool jsUpdated = await EnsureFileContentAsync(extensionJsPath, EXTENSION_JS, cancellationToken).ConfigureAwait(false);
            _updatePending = jsExisted && jsUpdated;
            bool metadataUpdated = await EnsureFileContentAsync(metadataJsonPath, METADATA_JSON, cancellationToken).ConfigureAwait(false);

            if (jsUpdated || metadataUpdated || allowListUpdated)
            {
                var action = wasFreshInstall ? "installed" : "updated";
                Log.Information("[GnomePositionProvider] Extension files {Action} successfully", action);
            }
            else
            {
                Log.Debug("[GnomePositionProvider] Extension files already up to date at {Path}", extensionPath);
            }

            if (_updatePending)
            {
                // GNOME Shell on Wayland keeps running the old extension code until the next login.
                Log.Warning("[GnomePositionProvider] Extension code was updated; log out and back in to activate the new version");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Provider disposal interrupted extension setup.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[GnomePositionProvider] Failed to install GNOME extension");
            PublishExtensionStatus(ExtensionStatusCode.Error, "Failed to install GNOME extension");
        }
    }

    internal static async Task<bool> EnsureFileContentAsync(
        string filePath,
        string expectedContent,
        CancellationToken cancellationToken = default)
    {
        if (File.Exists(filePath))
        {
            var existingContent = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (string.Equals(existingContent, expectedContent, StringComparison.Ordinal))
            {
                return false;
            }
        }

        await File.WriteAllTextAsync(filePath, expectedContent, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> CheckExtensionEnabledAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_extensionsClient is null)
            {
                return false;
            }

            return await IsExtensionEnabledAsync(() => _extensionsClient.GetExtensionInfoAsync(GnomeAllowedClients.ExtensionUuid))
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug(ex, "[GnomePositionProvider] Failed to check extension status via DBus");
            return false;
        }
    }

    private async Task<bool> EnableExtensionAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_extensionsClient is null)
            {
                return false;
            }

            return await _extensionsClient.EnableExtensionAsync(GnomeAllowedClients.ExtensionUuid)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[GnomePositionProvider] Exception while trying to enable extension via DBus");
            return false;
        }
    }

    private async Task ValidateExtensionStatusAsync(GnomeTrackerClient tracker, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await CheckExtensionEnabledAsync(cancellationToken).ConfigureAwait(false))
        {
            Log.Information("[GnomePositionProvider] Extension is not enabled, attempting to enable via DBus...");

            if (!await EnableExtensionAsync(cancellationToken).ConfigureAwait(false))
            {
                NotifyExtensionIssue("Please enable GNOME extension manually or restart your session");
                return;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            if (!await CheckExtensionEnabledAsync(cancellationToken).ConfigureAwait(false))
            {
                NotifyExtensionIssue("GNOME extension requires logout/login to activate");
                return;
            }
        }

        // Shell's enabled flag does not prove this D-Bus sender can use the tracker.
        _ = await QueryResolutionAsync(tracker, cancellationToken).ConfigureAwait(false);
    }

    private void NotifyExtensionIssue(string message)
    {
        Log.Warning("[GnomePositionProvider] {Message}", message);
        IsTrackerAvailable = false;
        PublishExtensionStatus(ExtensionStatusCode.Warning, message);
    }

    private void PublishExtensionStatus(ExtensionStatusCode code, string message)
    {
        if (_updatePending && code is not ExtensionStatusCode.Error)
        {
            code = ExtensionStatusCode.UpdatePending;
            message = "The CrossMacro GNOME extension was updated. Log out and back in to activate the new version.";
        }

        var args = new ExtensionStatusChangedEventArgs(code, message);
        CurrentExtensionStatus = args;
        ExtensionStatusUpdated?.Invoke(this, args);
    }

    private async Task InitializeAsync(string extensionPath, Func<DBusConnection> createConnection, CancellationToken cancellationToken)
    {
        LinuxDbusSession? dbusSession = null;

        try
        {
            // Ensure extension is installed before connecting
            // This runs on a background thread now, so it won't block startup
            await EnsureExtensionInstalledAsync(extensionPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (_disposed)
            {
                _ = _initializationTcs.TrySetResult(false);
                return;
            }

            dbusSession = await LinuxDbusSession.ConnectAsync(createConnection(), cancellationToken).ConfigureAwait(false);

            if (_disposed)
            {
                dbusSession.Dispose();
                _ = _initializationTcs.TrySetResult(false);
                return;
            }

            _dbusSession = dbusSession;
            _extensionsClient = dbusSession.CreateGnomeShellExtensionsClient();
            _trackerClient = dbusSession.CreateGnomeTrackerClient();

            // Now that we are connected, check status via DBus
            await ValidateExtensionStatusAsync(_trackerClient, cancellationToken).ConfigureAwait(false);

            try
            {
                _positionChangedSubscription = await _trackerClient
                    .WatchPositionChangedAsync(OnPositionChangedNotification)
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Debug(
                    ex,
                    "[GnomePositionProvider] Position-change signal is unavailable; activity polling remains enabled");
            }

            if (_disposed)
            {
                _positionChangedSubscription?.Dispose();
                _positionChangedSubscription = null;
                dbusSession.Dispose();
                _dbusSession = null;
                _extensionsClient = null;
                _trackerClient = null;
                _ = _initializationTcs.TrySetResult(false);
                return;
            }

            _isInitialized = true;
            _ = _initializationTcs.TrySetResult(true);
            Log.Information("[GnomePositionProvider] Connected to DBus service");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _positionChangedSubscription?.Dispose();
            _positionChangedSubscription = null;
            dbusSession?.Dispose();
            _dbusSession = null;
            _extensionsClient = null;
            _trackerClient = null;
            _isInitialized = false;
            _ = _initializationTcs.TrySetResult(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _positionChangedSubscription?.Dispose();
            _positionChangedSubscription = null;
            dbusSession?.Dispose();
            _dbusSession = null;
            _extensionsClient = null;
            _trackerClient = null;
            Log.LogError(ex, "[GnomePositionProvider] Failed to initialize DBus connection");
            IsSupported = false;
            NotifyExtensionIssue("Could not connect to the CrossMacro GNOME extension.");
            _ = _initializationTcs.TrySetResult(false);
        }
    }

    private async Task<bool> EnsureInitializedAsync()
    {
        if (_disposed)
        {
            return false;
        }

        if (_isInitialized)
        {
            return true;
        }

        // Wait for initialization with timeout (only on first call)
        try
        {
            var completedTask = await Task.WhenAny(_initializationTcs.Task, Task.Delay(2000, _lifetimeToken)).ConfigureAwait(false);
            return completedTask == _initializationTcs.Task && await _initializationTcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<(int X, int Y)?> GetAbsolutePositionAsync()
    {
        if (!IsSupported || !await EnsureInitializedAsync().ConfigureAwait(false) || _trackerClient is null)
        {
            return null;
        }

        return await TryGetAbsolutePositionAsync(_trackerClient.GetPositionAsync).ConfigureAwait(false);
    }

    public async Task<(int Width, int Height)?> GetScreenResolutionAsync()
    {
        if (!IsSupported || !await EnsureInitializedAsync().ConfigureAwait(false) || _trackerClient is null)
        {
            return null;
        }

        return await QueryResolutionAsync(_trackerClient, _lifetimeToken).ConfigureAwait(false);
    }

    private async Task<(int Width, int Height)?> QueryResolutionAsync(GnomeTrackerClient tracker, CancellationToken cancellationToken)
    {
        var queryResult = await TryGetScreenResolutionAsync(
            () => LinuxDbusTransportBoundary.AwaitReplyAsync(tracker.GetResolutionAsync(), TimeSpan.FromSeconds(2), cancellationToken),
            _resolutionUnavailableLogged).ConfigureAwait(false);

        if (queryResult.Resolution is not null && !IsTrackerAvailable)
        {
            IsTrackerAvailable = true;
            PublishExtensionStatus(ExtensionStatusCode.Enabled, "GNOME extension is enabled");
        }
        else if (queryResult.Resolution is null && (IsTrackerAvailable || CurrentExtensionStatus is null))
        {
            NotifyExtensionIssue("The CrossMacro GNOME extension is not responding or denied access. Check the extension or restart your session.");
        }

        _resolutionUnavailableLogged = queryResult.ResolutionUnavailableLogged;
        return queryResult.Resolution;
    }

    public async Task<(byte[] Pixels, int Stride, ScreenPixelFormat Format, ScreenAlphaMode AlphaMode)?> CaptureAreaAsync(ScreenRect region)
    {
        if (!IsSupported || !await EnsureInitializedAsync().ConfigureAwait(false) || _trackerClient is null)
        {
            return null;
        }

        try
        {
            var (base64, stride, hasAlpha) = await _trackerClient.CaptureAreaAsync(region.X, region.Y, region.Width, region.Height).ConfigureAwait(false);
            var pixels = Convert.FromBase64String(base64);
            var format = hasAlpha ? ScreenPixelFormat.Abgr8888 : ScreenPixelFormat.Rgb24;
            return (pixels, stride, format, hasAlpha ? ScreenAlphaMode.Straight : ScreenAlphaMode.Opaque);
        }
        catch (DBusExceptionBase ex) when (GnomeTrackerClient.IsUnavailable(ex))
        {
            NotifyExtensionIssue("The CrossMacro GNOME extension is unavailable for screen capture.");
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug(ex, "[GnomePositionProvider] Failed to capture area via DBus extension");
            return null;
        }
    }

    internal static async Task<bool> IsExtensionEnabledAsync(Func<Task<IDictionary<string, object>>> getExtensionInfo)
    {
        var info = await getExtensionInfo().ConfigureAwait(false);
        return TryReadEnabledState(info);
    }

    internal static bool TryReadEnabledState(IDictionary<string, object>? info)
    {
        if (info is null || !info.TryGetValue("state", out var stateObj))
        {
            return false;
        }

        return stateObj switch
        {
            double stateValue => Math.Abs(stateValue - 1) < double.Epsilon * 10,
            int stateValue => stateValue is 1,
            uint stateValue => stateValue is 1,
            long stateValue => stateValue is 1,
            _ => false,
        };
    }

    internal static async Task<(int X, int Y)?> TryGetAbsolutePositionAsync(Func<Task<(int x, int y)>> getPosition)
    {
        try
        {
            var (x, y) = await getPosition().ConfigureAwait(false);
            return (x, y);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug(ex, "[GnomePositionProvider] Failed to get position");
            return null;
        }
    }

    /// <summary>
    /// Asks the extension for the current resolution. Nothing is cached, because the layout changes when
    /// monitors are plugged in or removed or the scale changes.
    /// </summary>
    internal static async Task<ResolutionQueryResult> TryGetScreenResolutionAsync(
        Func<Task<(int width, int height)>> getResolution,
        bool resolutionUnavailableLogged)
    {
        try
        {
            var (width, height) = await getResolution().ConfigureAwait(false);
            if (width <= 0 || height <= 0)
            {
                if (!resolutionUnavailableLogged)
                {
                    Log.Warning("[GnomePositionProvider] Resolution unavailable because the extension returned invalid dimensions: {Width}x{Height}", width, height);
                    resolutionUnavailableLogged = true;
                }

                return new ResolutionQueryResult(Resolution: null, resolutionUnavailableLogged);
            }

            var resolved = (width, height);
            return new ResolutionQueryResult(resolved, ResolutionUnavailableLogged: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (IsResolutionServiceUnavailable(ex))
            {
                if (!resolutionUnavailableLogged)
                {
                    Log.Warning("[GnomePositionProvider] Resolution unavailable until extension is active: {Error}", ex.Message);
                    resolutionUnavailableLogged = true;
                }
                else
                {
                    Log.Debug("[GnomePositionProvider] Resolution service still unavailable: {Error}", ex.Message);
                }

                return new ResolutionQueryResult(Resolution: null, resolutionUnavailableLogged);
            }

            Log.LogError(ex, "[GnomePositionProvider] Failed to get resolution");
            return new ResolutionQueryResult(Resolution: null, resolutionUnavailableLogged);
        }
    }

    internal readonly record struct ResolutionQueryResult(
        (int Width, int Height)? Resolution,
        bool ResolutionUnavailableLogged);

    private static bool IsResolutionServiceUnavailable(Exception ex)
    {
        if (ex is DBusExceptionBase dbus)
        {
            return GnomeTrackerClient.IsUnavailable(dbus);
        }

        var message = ex.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        return message.Contains("org.freedesktop.DBus.Error.ServiceUnknown", StringComparison.OrdinalIgnoreCase)
            || message.Contains("The name is not activatable", StringComparison.OrdinalIgnoreCase)
            || message.Contains("org.freedesktop.DBus.Error.UnknownObject", StringComparison.OrdinalIgnoreCase);
    }

    private void OnPositionChangedNotification(Exception? exception, (int x, int y) position)
    {
        if (_disposed)
        {
            return;
        }

        if (exception is not null)
        {
            Log.Debug(exception, "[GnomePositionProvider] Position-change signal subscription ended");
            return;
        }

        try
        {
            PositionChanged?.Invoke(
                this,
                new MousePositionChangedEventArgs(position.x, position.y));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "[GnomePositionProvider] PositionChanged subscriber threw");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCancellation.Cancel();
        _positionChangedSubscription?.Dispose();
        _positionChangedSubscription = null;
        _extensionsClient = null;
        _trackerClient = null;
        _isInitialized = false;
        _dbusSession?.Dispose();
        _dbusSession = null;
        _lifetimeCancellation.Dispose();
        GC.SuppressFinalize(this);
    }
}
