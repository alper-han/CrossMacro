namespace CrossMacro.Daemon.Tests.Services;

/// <summary>
/// The daemon owns the machine's physical input devices, so a client is only served while its own login
/// session is the active session of its seat, not merely when it connected.
/// </summary>
public sealed partial class SessionHandlerTests
{
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromHours(1);

    private static SessionHandler CreateSessionGatedHandler(
        FakeSecurityService security,
        FakeVirtualDeviceManager virtualDevice,
        FakeInputCaptureManager capture,
        IClientSessionActivity? activity,
        TimeSpan? pollInterval = null) =>
        new(
            security,
            virtualDevice,
            capture,
            new FakeClientSessionResolver(activity),
            activityPollInterval: pollInterval ?? IdlePollInterval);

    private static void SendSingleKeyBatch(BinaryWriter writer, int requestId, int keyCode = InputEventCode.KEY_A, int value = 1)
    {
        writer.Write((byte)IpcOpCode.SimulateEventBatch);
        writer.Write(requestId);
        writer.Write(1);
        writer.Write(UInputNative.EV_KEY);
        writer.Write((ushort)keyCode);
        writer.Write(value);
        writer.Write(0L);
        writer.Flush();
    }

    private static string ReadSimulationBatchFailure(BinaryReader reader, int requestId)
    {
        Assert.Equal(IpcOpCode.SimulationBatchFailed, (IpcOpCode)reader.ReadByte());
        Assert.Equal(requestId, reader.ReadInt32());
        return reader.ReadString();
    }

    private static void ReadSimulationBatchCompleted(BinaryReader reader, int requestId)
    {
        Assert.Equal(IpcOpCode.SimulationBatchCompleted, (IpcOpCode)reader.ReadByte());
        Assert.Equal(requestId, reader.ReadInt32());
        Assert.Equal(1, reader.ReadInt32());
    }

    private static void ReadForwardedKeyEvent(BinaryReader reader, int expectedCode, int expectedValue)
    {
        Assert.Equal(IpcOpCode.InputEvent, (IpcOpCode)reader.ReadByte());
        Assert.Equal((byte)InputEventType.Key, reader.ReadByte());
        Assert.Equal(expectedCode, reader.ReadInt32());
        Assert.Equal(expectedValue, reader.ReadInt32());
        _ = reader.ReadInt64();
    }

    private static void ReadForwardedReportEnd(BinaryReader reader)
    {
        Assert.Equal(IpcOpCode.InputEvent, (IpcOpCode)reader.ReadByte());
        Assert.Equal((byte)InputEventType.Sync, reader.ReadByte());
        Assert.Equal(UInputNative.SYN_REPORT, reader.ReadInt32());
        Assert.Equal(0, reader.ReadInt32());
        _ = reader.ReadInt64();
    }

    private static UInputNative.input_event KeyEvent(ushort code, int value) =>
        new() { type = UInputNative.EV_KEY, code = code, value = value };

    [Fact]
    public async Task RunAsync_WhenSessionIsInactive_ShouldNotForwardCapturedEventsAndResumeWhenActive()
    {
        var security = new FakeSecurityService();
        var virtualDevice = new FakeVirtualDeviceManager();
        var capture = new FakeInputCaptureManager();
        var activity = new FakeClientSessionActivity();
        var handler = CreateSessionGatedHandler(security, virtualDevice, capture, activity);

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);
        SendStartCaptureCommand(reader, writer, requestId: 1);

        capture.Emit(KeyEvent((ushort)InputEventCode.KEY_A, 1));
        ReadForwardedKeyEvent(reader, InputEventCode.KEY_A, 1);

        // A user switch: whatever is typed on the seat now belongs to someone else.
        activity.Active = false;
        SendSingleKeyBatch(writer, requestId: 2);

        // The rest of the forwarded press happens in the background, so the client is told it ended. Otherwise it
        // keeps the key held, and shortcuts or recordings built on it stay broken after the user comes back.
        ReadForwardedKeyEvent(reader, InputEventCode.KEY_A, 0);
        ReadForwardedReportEnd(reader);
        _ = ReadSimulationBatchFailure(reader, requestId: 2);

        capture.Emit(KeyEvent((ushort)InputEventCode.KEY_B, 1));
        capture.Emit(new UInputNative.input_event { type = UInputNative.EV_SYN, code = UInputNative.SYN_REPORT });
        AssertNoMessageAvailable(stream, reader, TimeSpan.FromMilliseconds(400));

        // Coming back resumes by itself: same connection, same capture, no prompt.
        activity.Active = true;
        SendSingleKeyBatch(writer, requestId: 3);
        ReadSimulationBatchCompleted(reader, requestId: 3);

        capture.Emit(KeyEvent((ushort)InputEventCode.KEY_C, 1));
        ReadForwardedKeyEvent(reader, InputEventCode.KEY_C, 1);

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionIsInactive_ShouldRejectSimulationWithoutTouchingTheDevice()
    {
        var security = new FakeSecurityService();
        var virtualDevice = new FakeVirtualDeviceManager();
        var activity = new FakeClientSessionActivity(active: false);
        var handler = CreateSessionGatedHandler(security, virtualDevice, new FakeInputCaptureManager(), activity);

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);

        // The single-event opcode has no reply, so it is dropped; the batch behind it proves it was.
        writer.Write((byte)IpcOpCode.SimulateEvent);
        writer.Write(UInputNative.EV_KEY);
        writer.Write(UInputNative.BTN_LEFT);
        writer.Write(1);
        SendSingleKeyBatch(writer, requestId: 7);

        var message = ReadSimulationBatchFailure(reader, requestId: 7);
        Assert.Contains("not the active session", message, StringComparison.Ordinal);
        Assert.Empty(virtualDevice.SentEvents);
        Assert.Empty(security.SimulationCalls);

        activity.Active = true;
        SendSingleKeyBatch(writer, requestId: 8);
        ReadSimulationBatchCompleted(reader, requestId: 8);
        _ = Assert.Single(virtualDevice.SentEvents);

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionIsInactive_ShouldRefuseToStartCapture()
    {
        var security = new FakeSecurityService();
        var capture = new FakeInputCaptureManager();
        var handler = CreateSessionGatedHandler(
            security, new FakeVirtualDeviceManager(), capture, new FakeClientSessionActivity(active: false));

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);

        writer.Write((byte)IpcOpCode.StartCapture);
        writer.Write(11);
        writer.Write(value: true);
        writer.Write(value: true);
        writer.Flush();

        Assert.Equal(IpcOpCode.CaptureStartFailed, (IpcOpCode)reader.ReadByte());
        Assert.Equal(11, reader.ReadInt32());
        Assert.Contains("not the active session", reader.ReadString(), StringComparison.Ordinal);
        Assert.Equal(0, capture.StartCaptureCalls);

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionBecomesInactiveWhileIdle_ShouldReleasePressedKeys()
    {
        var virtualDevice = new FakeVirtualDeviceManager();
        var activity = new FakeClientSessionActivity();
        var handler = CreateSessionGatedHandler(
            new FakeSecurityService(),
            virtualDevice,
            new FakeInputCaptureManager(),
            activity,
            pollInterval: TimeSpan.FromMilliseconds(20));

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);
        Assert.Equal(0, virtualDevice.ReleasePressedKeysCalls);

        // No request is in flight: the background poll alone has to notice the switch.
        activity.Active = false;
        await WaitUntilAsync(() => virtualDevice.ReleasePressedKeysCalls >= 1, TimeSpan.FromSeconds(3));

        // Coming back must not release anything again.
        activity.Active = true;
        SendSingleKeyBatch(writer, requestId: 5);
        ReadSimulationBatchCompleted(reader, requestId: 5);
        Assert.Equal(1, virtualDevice.ReleasePressedKeysCalls);

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionBecomesInactiveDuringBatch_ShouldStopBatchAndReportFailure()
    {
        var virtualDevice = new FakeVirtualDeviceManager { BlockSendEventsUntilCanceled = true };
        var activity = new FakeClientSessionActivity();
        var handler = CreateSessionGatedHandler(
            new FakeSecurityService(),
            virtualDevice,
            new FakeInputCaptureManager(),
            activity,
            pollInterval: TimeSpan.FromMilliseconds(20));

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);
        SendSingleKeyBatch(writer, requestId: 9);
        await virtualDevice.SendEventsBlocked.Task.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);

        activity.Active = false;

        var message = ReadSimulationBatchFailure(reader, requestId: 9);
        Assert.Contains("not the active session", message, StringComparison.Ordinal);
        await WaitUntilAsync(() => virtualDevice.ReleasePressedKeysCalls >= 1, TimeSpan.FromSeconds(3));

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionSwitchesWhileClientHoldsAKey_ShouldRefuseTheContinuationUntilTheClientReleasesIt()
    {
        var virtualDevice = new FakeVirtualDeviceManager();
        var activity = new FakeClientSessionActivity();
        var handler = CreateSessionGatedHandler(new FakeSecurityService(), virtualDevice, new FakeInputCaptureManager(), activity);

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        CompleteHandshake(reader, writer);
        SendSingleKeyBatch(writer, requestId: 1, InputEventCode.KEY_LEFTCTRL);
        ReadSimulationBatchCompleted(reader, requestId: 1);

        // The switch releases Ctrl, but the macro still believes it is held.
        activity.Active = false;
        SendSingleKeyBatch(writer, requestId: 2, InputEventCode.KEY_B);
        Assert.Contains("not the active session", ReadSimulationBatchFailure(reader, requestId: 2), StringComparison.Ordinal);
        activity.Active = true;

        // Back in the foreground, the C that was meant as Ctrl+C must not arrive as a plain C.
        SendSingleKeyBatch(writer, requestId: 3, InputEventCode.KEY_C);
        Assert.Contains("left the foreground while keys", ReadSimulationBatchFailure(reader, requestId: 3), StringComparison.Ordinal);

        // The client's cleanup releases what it held; after that it is served normally.
        SendSingleKeyBatch(writer, requestId: 4, InputEventCode.KEY_LEFTCTRL, value: 0);
        ReadSimulationBatchCompleted(reader, requestId: 4);
        SendSingleKeyBatch(writer, requestId: 5, InputEventCode.KEY_C);
        ReadSimulationBatchCompleted(reader, requestId: 5);

        Assert.Equal(1, virtualDevice.SentEvents.Count(e => e == (UInputNative.EV_KEY, (ushort)InputEventCode.KEY_C, 1)));
        Assert.DoesNotContain(virtualDevice.SentEvents, e => e.Code == (ushort)InputEventCode.KEY_B);

        socketPair.Client.Dispose();
        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);
    }

    [Fact]
    public async Task RunAsync_WhenSessionCannotBeResolved_ShouldRefuseTheClientAndAuditIt()
    {
        var security = new FakeSecurityService();
        var virtualDevice = new FakeVirtualDeviceManager();
        var handler = CreateSessionGatedHandler(security, virtualDevice, new FakeInputCaptureManager(), activity: null);

        await using var socketPair = await UnixSocketPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var runTask = StartSessionOnBackgroundThreadAsync(handler, socketPair.Server, uid: 1001, pid: 4321, cts.Token);
        using var stream = new NetworkStream(socketPair.Client, ownsSocket: false);
        stream.ReadTimeout = 3000;
        using var reader = new BinaryReader(stream);
        using var writer = new BinaryWriter(stream);

        writer.Write((byte)IpcOpCode.Handshake);
        writer.Write(IpcProtocol.ProtocolVersion);
        writer.Flush();

        Assert.Equal(IpcOpCode.Error, (IpcOpCode)reader.ReadByte());
        Assert.Contains("login session", reader.ReadString(), StringComparison.Ordinal);

        await runTask.WaitAsync(TimeSpan.FromSeconds(3), TimeProvider.System, cts.Token);

        Assert.Equal([(1001u, 4321, "NO_LOGIN_SESSION")], security.SessionRejections);
        Assert.Empty(virtualDevice.ConfigureCalls);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), TimeProvider.System, cts.Token);
            }
            catch (OperationCanceledException ex)
            {
                throw new TimeoutException("Condition was not met in time.", ex);
            }
        }
    }
}
