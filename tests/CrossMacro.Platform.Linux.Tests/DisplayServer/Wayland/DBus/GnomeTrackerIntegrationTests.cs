using CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;
using static CrossMacro.Platform.Linux.Tests.DisplayServer.Wayland.DBus.DbusIntegrationTestSupport;

namespace CrossMacro.Platform.Linux.Tests.DisplayServer.Wayland.DBus;

public sealed class GnomeTrackerIntegrationTests : IDisposable
{
    private const string AccessDenied = "io.github.alper_han.crossmacro.Tracker.Error.AccessDenied";
    private readonly DirectoryInfo _extension = Directory.CreateTempSubdirectory("CrossMacroGnome_");
    private static readonly LinuxEnvironmentSnapshot GnomeSession = default(LinuxEnvironmentSnapshot) with
    {
        CurrentDesktop = "GNOME",
        SessionType = "wayland",
    };

    public void Dispose() => _extension.Delete(recursive: true);

    [DbusSessionFact]
    public async Task WindowList_RegistersBeforeFirstCallWithoutInstallingOrEnablingTheExtension()
    {
        var list = Path.Combine(_extension.FullName, GnomeAllowedClients.FileName);
        File.WriteAllText(list, "/opt/previous/CrossMacro.UI\n");
        var executable = File.ResolveLinkTarget("/proc/self/exe", returnFinalTarget: true)!.FullName;
        var tracker = new Tracker
        {
            Authorize = () => File.ReadAllLines(list).Contains(executable, StringComparer.Ordinal),
        };
        await using var bus = await CreatePrivateSessionBusAsync();
        using var service = bus.CreateConnection();
        await ConnectTrackerAsync(service, tracker);
        await using var manager = new GnomeWindowManager(_extension.FullName, bus.CreateConnection);

        var windows = await manager.GetWindowsAsync().WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);

        Assert.Empty(windows);
        Assert.Equal(["/opt/previous/CrossMacro.UI", executable], File.ReadAllLines(list));
        Assert.Equal([list], Directory.GetFiles(_extension.FullName));
    }

    [DbusSessionFact]
    public async Task WindowQuery_WhenTrackerRejectsCaller_DoesNotReportAnEmptyDesktop()
    {
        await using var bus = await CreatePrivateSessionBusAsync();
        using var service = bus.CreateConnection();
        await ConnectTrackerAsync(service, new Tracker { Authorize = static () => false });
        await using var manager = new GnomeWindowManager(_extension.FullName, bus.CreateConnection);

        var error = await Assert.ThrowsAsync<IOException>(() => manager.GetWindowsAsync()
            .WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None));

        Assert.Equal(AccessDenied, Assert.IsType<DBusErrorReplyException>(error.InnerException).ErrorName);
    }

    [DbusSessionFact]
    public async Task EnabledExtension_WhenResolutionIsDenied_IsNotReadyForCapture()
    {
        await using var bus = await CreatePrivateSessionBusAsync();
        using var service = bus.CreateConnection();
        await ConnectShellAsync(service, new Tracker { Authorize = static () => false });
        using var position = new GnomePositionProvider(GnomeSession, _extension.FullName, bus.CreateConnection);
        using var readiness = new GnomeScreenReadingReadiness(position);
        await readiness.Initialization.WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);
        using var provider = new GnomeExtensionScreenFrameProvider(position);

        Assert.True(readiness.IsSession);
        Assert.False(readiness.IsAvailable);
        Assert.False(provider.IsSupported);
        Assert.Equal(ExtensionStatusCode.Warning, position.CurrentExtensionStatus?.Code);
    }

    [DbusSessionFact]
    public async Task ExtensionUpdate_PreservesLogoutNoticeWhileTrackerStillWorks()
    {
        File.WriteAllText(Path.Combine(_extension.FullName, "extension.js"), "old version");
        File.WriteAllText(Path.Combine(_extension.FullName, "metadata.json"), "{}");
        await using var bus = await CreatePrivateSessionBusAsync();
        using var service = bus.CreateConnection();
        await ConnectShellAsync(service, new Tracker());
        using var position = new GnomePositionProvider(GnomeSession, _extension.FullName, bus.CreateConnection);
        using var readiness = new GnomeScreenReadingReadiness(position);
        await readiness.Initialization.WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);
        using var provider = new GnomeExtensionScreenFrameProvider(position);

        Assert.Equal((1920, 1080), await position.GetScreenResolutionAsync());
        Assert.True(readiness.IsAvailable);
        Assert.True(provider.IsSupported);
        Assert.Equal(ExtensionStatusCode.UpdatePending, position.CurrentExtensionStatus?.Code);
    }

    [DbusSessionFact]
    public Task TrackerDeniedDuringResolution_FallsBackToPortal() => CheckCaptureAsync("GetResolution", AccessDenied, expectPortal: true);

    [DbusSessionFact]
    public Task TrackerDisappearsDuringCapture_FallsBackToPortal() => CheckCaptureAsync("CaptureArea", "org.freedesktop.DBus.Error.UnknownObject", expectPortal: true);

    [DbusSessionFact]
    public Task CaptureFailed_DoesNotRetryUsingPortal() => CheckCaptureAsync("CaptureArea", "io.github.alper_han.crossmacro.Tracker.Error.Failed", expectPortal: false);

    private async Task CheckCaptureAsync(string method, string error, bool expectPortal)
    {
        var tracker = new Tracker();
        await using var bus = await CreatePrivateSessionBusAsync();
        using var service = bus.CreateConnection();
        await ConnectShellAsync(service, tracker);
        using var position = new GnomePositionProvider(GnomeSession, _extension.FullName, bus.CreateConnection);
        using var readiness = new GnomeScreenReadingReadiness(position);
        await readiness.Initialization.WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);
        Assert.True(readiness.IsAvailable);

        var detector = Substitute.For<ILinuxScreenReaderCapabilityDetector>();
        _ = detector.EnsureReadyAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _ = detector.GetSnapshot().Returns(LinuxScreenReaderCapabilitySnapshot.Initializing() with
        {
            GnomeExtension = LinuxScreenReaderBackendCapability.Available(LinuxScreenReaderBackend.GnomeExtension),
            Portal = LinuxScreenReaderBackendCapability.Available(LinuxScreenReaderBackend.Portal),
        });
        var portal = Substitute.For<IScreenFrameProvider>();
        var bounds = new ScreenRect(0, 0, 1, 1);
        using var frame = new ScreenFrame(bounds, 4, ScreenPixelFormat.Xrgb8888, new byte[4]);
        _ = portal.CaptureFrameAsync(bounds, Arg.Any<ScreenReadOptions>()).Returns(ScreenReadResultFactory.Success(frame));
        using var provider = new LinuxRequestAwareScreenFrameProvider(detector,
            [LinuxScreenReaderBackend.GnomeExtension, LinuxScreenReaderBackend.Portal],
            new LinuxScreenBackendRegistry([
                LinuxScreenBackendDescriptors.Gnome(readiness, support => new GnomeExtensionScreenFrameProvider(position, support)),
                LinuxScreenBackendDescriptors.Portal(create: _ => portal)]));

        tracker.Failure = (method, error);
        var result = await provider.CaptureFrameAsync(bounds, ScreenReadOptions.Default)
            .WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);

        if (expectPortal)
        {
            Assert.Same(frame, result.Value);
            Assert.False(readiness.IsAvailable);
        }
        else
        {
            Assert.Equal(ScreenReadErrorKind.CaptureFailed, result.ErrorKind);
            Assert.True(readiness.IsAvailable);
            _ = await portal.DidNotReceiveWithAnyArgs().CaptureFrameAsync(default, default);
        }
    }

    private static async Task ConnectTrackerAsync(DBusConnection service, Tracker tracker)
    {
        await service.ConnectAsync();
        service.AddMethodHandler(tracker);
        await service.RequestNameAsync(LinuxDbusTransportBoundary.TrackerServiceName, RequestNameOptions.Default)
            .WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);
    }

    private static async Task ConnectShellAsync(DBusConnection service, Tracker tracker)
    {
        await ConnectTrackerAsync(service, tracker);
        service.AddMethodHandler(new EnabledExtension());
        await service.RequestNameAsync(GnomeShellExtensionsClient.Service, RequestNameOptions.Default)
            .WaitAsync(SessionBusTimeout, TimeProvider.System, CancellationToken.None);
    }

    private static void Reply(MethodContext context, string signature, MessageWriterAction write)
    {
        var writer = context.CreateReplyWriter(signature);
        try
        {
            write(ref writer);
            context.Reply(writer.CreateMessage());
        }
        finally
        {
            writer.Dispose();
        }
    }

    private sealed class EnabledExtension : IPathMethodHandler
    {
        public string Path => GnomeShellExtensionsClient.Path;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.Request.MemberAsString is not "GetExtensionInfo")
            {
                context.ReplyUnknownMethodError();
                return default;
            }

            Reply(context, "a{sv}", static (ref MessageWriter writer) =>
            {
                var dictionary = writer.WriteDictionaryStart();
                writer.WriteString("state");
                writer.WriteVariantUInt32(1);
                writer.WriteDictionaryEnd(dictionary);
            });
            return default;
        }
    }

    private sealed class Tracker : IPathMethodHandler
    {
        public string Path => LinuxDbusTransportBoundary.TrackerObjectPath;
        public bool HandlesChildPaths => false;
        public Func<bool> Authorize { get; init; } = static () => true;
        public (string Method, string Error)? Failure { get; set; }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var method = context.Request.MemberAsString;
            if (!Authorize())
            {
                context.ReplyError(AccessDenied, "Caller is not an authorized CrossMacro client");
            }
            else if (Failure is { } failure && string.Equals(method, failure.Method, StringComparison.Ordinal))
            {
                context.ReplyError(failure.Error, "Tracker request failed");
            }
            else if (method is "GetResolution")
            {
                Reply(context, "ii", static (ref MessageWriter writer) =>
                {
                    writer.WriteInt32(1920);
                    writer.WriteInt32(1080);
                });
            }
            else if (method is "GetWindows")
            {
                Reply(context, "s", static (ref MessageWriter writer) => writer.WriteString("[]"));
            }
            else
            {
                context.ReplyUnknownMethodError();
            }

            return default;
        }
    }
}
