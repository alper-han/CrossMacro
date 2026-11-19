
namespace CrossMacro.Daemon.Tests.Services;

public sealed class CaptureForwardingCoordinatorTests
{
    [Fact]
    public async Task DrainAsync_WhenQueuedEventsAreDropped_CompletesAfterRemainingEventsForward()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var observer = new RecordingWriteGateObserver();
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 2, FakeClientSessions.CreateAlwaysActiveGate(), observer);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);
        var firstWriter = await session.WriterGate.EnterAsync(CancellationToken.None);

        var forwarder = coordinator.CreateEventForwarder(generation, session);
        var firstForward = Task.Run(() => forwarder(CreateEvent(1)), CancellationToken.None);
        await observer.WhenQueuedAsync(2).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
        forwarder(CreateEvent(2));
        forwarder(CreateEvent(3));
        forwarder(CreateEvent(4));
        var drain = coordinator.DrainAsync(CancellationToken.None);

        firstWriter.Dispose();
        await firstForward.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
        await drain.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

        writer.Flush();
        writerStream.Position = 0;
        using var outputReader = new BinaryReader(writerStream, System.Text.Encoding.UTF8, leaveOpen: true);
        foreach (var expectedCode in new[] { 1, 3, 4 })
        {
            Assert.Equal(IpcOpCode.InputEvent, (IpcOpCode)outputReader.ReadByte());
            Assert.Equal((byte)InputEventType.Key, outputReader.ReadByte());
            Assert.Equal(expectedCode, outputReader.ReadInt32());
            Assert.Equal(1, outputReader.ReadInt32());
            Assert.True(outputReader.ReadInt64() > 0);
        }

        Assert.Equal(writerStream.Length, outputReader.BaseStream.Position);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_WhenWriterGateIsStalled_CompletesAndCancelsPendingWrite()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var observer = new RecordingWriteGateObserver();
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 2, FakeClientSessions.CreateAlwaysActiveGate(), observer);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);
        var firstWriter = await session.WriterGate.EnterAsync(CancellationToken.None);

        try
        {
            var forwarder = coordinator.CreateEventForwarder(generation, session);
            forwarder(CreateEvent(1));
            await observer.WhenQueuedAsync(2).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

            await coordinator.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
            Assert.Equal(0, writerStream.Length);
        }
        finally
        {
            firstWriter.Dispose();
        }
    }

    [Fact]
    public async Task DrainAsync_WhenCanceledWhileWriteIsStalled_ShouldStopWaiting()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var observer = new RecordingWriteGateObserver();
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 2, FakeClientSessions.CreateAlwaysActiveGate(), observer);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);
        using var firstWriter = await session.WriterGate.EnterAsync(CancellationToken.None);

        var forwarder = coordinator.CreateEventForwarder(generation, session);
        forwarder(CreateEvent(1));
        await observer.WhenQueuedAsync(2).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

        using var cancellation = new CancellationTokenSource();
        var drain = coordinator.DrainAsync(cancellation.Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drain);

        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task EnqueueAfterDispose_IsIgnored()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 2, FakeClientSessions.CreateAlwaysActiveGate());
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        var forwarder = coordinator.CreateEventForwarder(generation, session);

        await coordinator.DisposeAsync();

        forwarder(CreateEvent(1));
        var lateForwarder = coordinator.CreateEventForwarder(generation, session);
        lateForwarder(CreateEvent(2));

        Assert.Equal(0, writerStream.Length);
    }

    [Fact]
    public async Task ForwardEvent_WhenStopRunsBeforeQueuedWrite_ShouldDropStaleEvent()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var observer = new RecordingWriteGateObserver();
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 16, FakeClientSessions.CreateAlwaysActiveGate(), observer);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);

        var firstWriter = await session.WriterGate.EnterAsync(CancellationToken.None);
        var firstWriterReleased = false;

        try
        {
            var forwarder = coordinator.CreateEventForwarder(generation, session);
            var forwardTask = Task.Factory.StartNew(
                () => forwarder(new CrossMacro.Platform.Linux.Native.UInput.UInputNative.input_event
                {
                    type = CrossMacro.Platform.Linux.Native.UInput.UInputNative.EV_KEY,
                    code = CrossMacro.Platform.Linux.Native.UInput.UInputNative.BTN_LEFT,
                    value = 1,
                }),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            await observer.WhenQueuedAsync(2).WaitAsync(TimeSpan.FromSeconds(10), TimeProvider.System, CancellationToken.None);

            coordinator.Stop();
            firstWriter.Dispose();
            firstWriterReleased = true;

            await forwardTask.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

            Assert.Equal(0, writerStream.Length);
        }
        finally
        {
            if (!firstWriterReleased)
            {
                firstWriter.Dispose();
            }
        }
    }

    [Fact]
    public async Task ForwardSynReport_HoldsWriterGateUntilFlushCompletes()
    {
        using var readerStream = new MemoryStream();
        await using var writerStream = new FlushBlockingStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 2, FakeClientSessions.CreateAlwaysActiveGate());
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);

        try
        {
            var forwarder = coordinator.CreateEventForwarder(generation, session);
            forwarder(new CrossMacro.Platform.Linux.Native.UInput.UInputNative.input_event
            {
                type = CrossMacro.Platform.Linux.Native.UInput.UInputNative.EV_SYN,
                code = CrossMacro.Platform.Linux.Native.UInput.UInputNative.SYN_REPORT,
            });

            await writerStream.FlushStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
            var controlWriter = session.WriterGate.EnterAsync(CancellationToken.None).AsTask();
            Assert.False(controlWriter.IsCompleted);

            writerStream.AllowFlush();
            using (await controlWriter.WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None))
            {
                writer.Write((byte)IpcOpCode.CaptureStarted);
            }

            await coordinator.DrainAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

            writerStream.Position = 0;
            using var outputReader = new BinaryReader(writerStream, System.Text.Encoding.UTF8, leaveOpen: true);
            Assert.Equal(IpcOpCode.InputEvent, (IpcOpCode)outputReader.ReadByte());
            _ = outputReader.ReadByte();
            _ = outputReader.ReadInt32();
            _ = outputReader.ReadInt32();
            _ = outputReader.ReadInt64();
            Assert.Equal(IpcOpCode.CaptureStarted, (IpcOpCode)outputReader.ReadByte());
        }
        finally
        {
            writerStream.AllowFlush();
            await coordinator.DisposeAsync();
        }
    }

    [Fact]
    public async Task ForwardEvent_WhenSessionSwitchesWhileEventWaitsForTheWriter_ShouldDropItEvenAfterTheSessionReturns()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var activity = new FakeClientSessionActivity();
        await using var gate = new ClientSessionGate(activity, static () => Task.CompletedTask);
        var observer = new RecordingWriteGateObserver();
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 16, gate, observer);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);
        var firstWriter = await session.WriterGate.EnterAsync(CancellationToken.None);

        try
        {
            coordinator.CreateEventForwarder(generation, session)(CreateEvent(1));
            await observer.WhenQueuedAsync(2).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

            // Captured while active, then the seat went to another user and came back before the write.
            activity.Active = false;
            Assert.False(await gate.RefreshAsync());
            activity.Active = true;
            Assert.True(await gate.RefreshAsync());
        }
        finally
        {
            firstWriter.Dispose();
        }

        await coordinator.DrainAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
        Assert.Equal(0, writerStream.Length);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task ActivateGeneration_WhenSessionSwitchedWhileStartWasPending_ShouldDropOnlyEventsFromBeforeTheSwitch()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var activity = new FakeClientSessionActivity();
        await using var gate = new ClientSessionGate(activity, static () => Task.CompletedTask);
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 16, gate);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        var forwarder = coordinator.CreateEventForwarder(generation, session);

        forwarder(CreateEvent(1));
        await coordinator.DrainAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);
        activity.Active = false;
        Assert.False(await gate.RefreshAsync());
        activity.Active = true;
        Assert.True(await gate.RefreshAsync());
        forwarder(CreateEvent(2));
        await coordinator.DrainAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

        var activation = coordinator.ActivateGeneration(generation);

        var buffered = Assert.Single(activation.BufferedEvents!);
        Assert.Equal(2, buffered.code);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Enqueue_WhenKeyPressArrivesAfterSwitchButBeforeThePoll_ShouldDropIt()
    {
        using var readerStream = new MemoryStream();
        using var writerStream = new MemoryStream();
        using var reader = new BinaryReader(readerStream);
        using var writer = new BinaryWriter(writerStream);
        var activity = new FakeClientSessionActivity();
        await using var gate = new ClientSessionGate(activity, static () => Task.CompletedTask);
        var session = new DaemonProtocolSession(reader, writer, writerStream, maxBufferedCaptureEvents: 16, gate);
        var coordinator = session.CaptureForwarding;
        var generation = coordinator.BeginPendingGeneration();
        _ = coordinator.ActivateGeneration(generation);

        // The seat already belongs to another user; the gate has not polled since.
        activity.Active = false;
        coordinator.CreateEventForwarder(generation, session)(CreateEvent(1));
        await coordinator.DrainAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, CancellationToken.None);

        Assert.True(gate.IsActive);
        Assert.Equal(0, writerStream.Length);
        await coordinator.DisposeAsync();
    }

    private static CrossMacro.Platform.Linux.Native.UInput.UInputNative.input_event CreateEvent(ushort code)
    {
        return new CrossMacro.Platform.Linux.Native.UInput.UInputNative.input_event
        {
            type = CrossMacro.Platform.Linux.Native.UInput.UInputNative.EV_KEY,
            code = code,
            value = 1,
        };
    }

    private sealed class FlushBlockingStream : MemoryStream
    {
        private readonly TaskCompletionSource _allowFlush = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FlushStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            _ = FlushStarted.TrySetResult();
            await _allowFlush.Task.WaitAsync(cancellationToken);
        }

        public void AllowFlush() => _allowFlush.TrySetResult();
    }
}
