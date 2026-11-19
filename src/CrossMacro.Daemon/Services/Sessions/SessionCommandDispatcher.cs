using System.Diagnostics;
using CrossMacro.Daemon.Services.Devices;

namespace CrossMacro.Daemon.Services.Sessions;

/// <summary>
/// Decodes and executes session commands without owning the handshake, read loop,
/// or teardown lifecycle.
/// </summary>
internal sealed class SessionCommandDispatcher
{
    private const int SlowSimulationBatchThresholdMilliseconds = 50;
    private readonly DaemonProtocolSession _session;
    private readonly ISecurityService _security;
    private readonly IVirtualDeviceManager _virtualDevice;
    private readonly IInputCaptureManager _inputCapture;

    internal SessionCommandDispatcher(
        DaemonProtocolSession session,
        ISecurityService security,
        IVirtualDeviceManager virtualDevice,
        IInputCaptureManager inputCapture)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _virtualDevice = virtualDevice ?? throw new ArgumentNullException(nameof(virtualDevice));
        _inputCapture = inputCapture ?? throw new ArgumentNullException(nameof(inputCapture));
    }

    internal async Task DispatchAsync(IpcOpCode opcode, uint uid, int pid, CancellationToken token)
    {
        switch (opcode)
        {
            case IpcOpCode.StartCapture:
                await HandleStartCaptureCommandAsync(uid, pid, token).ConfigureAwait(false);
                break;
            case IpcOpCode.StopCapture:
                await HandleStopCaptureCommandAsync(uid, pid, token).ConfigureAwait(false);
                break;
            case IpcOpCode.ConfigureResolution:
                await HandleConfigureResolutionCommandAsync(token).ConfigureAwait(false);
                break;
            case IpcOpCode.SimulateEvent:
                await HandleSimulateEventCommandAsync(uid, pid, token).ConfigureAwait(false);
                break;
            case IpcOpCode.SimulateEventBatch:
                await HandleSimulateEventBatchCommandAsync(uid, pid, token).ConfigureAwait(false);
                break;
            default:
                throw new InvalidDataException($"Unknown OpCode: {opcode}");
        }
    }

    private async Task HandleStartCaptureCommandAsync(uint uid, int pid, CancellationToken token)
    {
        var (requestId, captureMouse, captureKb) = IpcMessageCodec.ReadCaptureStartPayload(_session.Reader);
        _security.LogCaptureStart(uid, pid, captureMouse, captureKb);

        if (!await _session.SessionGate.RefreshAsync().ConfigureAwait(false))
        {
            using (await _session.WriterGate.EnterAsync(token).ConfigureAwait(false))
            {
                IpcMessageCodec.WriteRequestFailure(
                    _session.Writer, IpcOpCode.CaptureStartFailed, requestId, ClientSessionGate.InactiveMessage);
            }

            await _session.Stream.FlushAsync(token).ConfigureAwait(false);
            return;
        }

        var requestGeneration = _session.CaptureForwarding.BeginPendingGeneration();

        CaptureStartResult result;
        try
        {
            result = _inputCapture.StartCapture(
                captureMouse,
                captureKb,
                _session.CaptureForwarding.CreateEventForwarder(requestGeneration, _session));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[SessionHandler] Capture manager threw during StartCapture");
            result = CaptureStartResult.Failed(
                "Failed to start capture due to internal error: " + ex.Message);
        }

        await _session.CaptureForwarding.DrainAsync(token).ConfigureAwait(false);

        using (await _session.WriterGate.EnterAsync(token).ConfigureAwait(false))
        {
            if (result.Success)
            {
                var activation = _session.CaptureForwarding.ActivateGeneration(requestGeneration);

                IpcMessageCodec.WriteCaptureStarted(_session.Writer, requestId);

                if (activation.DroppedPendingCaptureEvents > 0)
                {
                    Log.Warning(
                        "[SessionHandler] Dropped {DroppedCount} pending capture event(s) while waiting for startup acknowledgement (Generation={Generation})",
                        activation.DroppedPendingCaptureEvents,
                        requestGeneration);
                }

                if (activation.HasBufferedEvents)
                {
                    while (activation.BufferedEvents is { Count: > 0 } bufferedEvents)
                    {
                        var bufferedEvent = bufferedEvents.Dequeue();
                        _session.WriteInputEvent(bufferedEvent);
                    }
                }
            }
            else
            {
                IpcMessageCodec.WriteRequestFailure(_session.Writer, IpcOpCode.CaptureStartFailed,
                    requestId, result.ErrorMessage ?? "Failed to start capture.");
                _session.CaptureForwarding.ResetAfterFailedStart(requestGeneration);
            }
        }

        await _session.Stream.FlushAsync(token).ConfigureAwait(false);
    }

    private async Task HandleStopCaptureCommandAsync(uint uid, int pid, CancellationToken token)
    {
        _security.LogCaptureStop(uid, pid);
        using (await _session.WriterGate.EnterAsync(token).ConfigureAwait(false))
        {
            _session.CaptureForwarding.Stop();
        }

        _inputCapture.StopCapture();
    }

    private async Task HandleConfigureResolutionCommandAsync(CancellationToken token)
    {
        var (width, height) = IpcMessageCodec.ReadResolutionPayload(_session.Reader);
        await _virtualDevice.ConfigureAsync(width, height, token).ConfigureAwait(false);
    }

    private async Task HandleSimulateEventCommandAsync(uint uid, int pid, CancellationToken token)
    {
        var (type, code, value) = IpcMessageCodec.ReadSingleSimulationPayload(_session.Reader);
        var active = await _session.SessionGate.RefreshAsync().ConfigureAwait(false);
        // Same rules as a batch: the refresh records the keys a switch released, and releases settle them even when refused.
        var interrupted = _session.RefusesSimulationAfterInterruption([new IpcSimulationRequest { Type = type, Code = code, Value = value }]);
        if (!active || interrupted)
        {
            // This opcode has no reply to carry a failure; the event is dropped.
            Log.Debug("[SessionHandler] Dropped simulated event: client session is not active or was interrupted");
            return;
        }

        await _virtualDevice.SendEventAsync(type, code, value, token).ConfigureAwait(false);
        _security.LogSimulation(uid, pid, type, code, value);
    }

    private async Task HandleSimulateEventBatchCommandAsync(uint uid, int pid, CancellationToken token)
    {
        var requestId = IpcMessageCodec.ReadRequestId(_session.Reader);
        var batch = IpcMessageCodec.ReadSimulationBatch(_session.Reader);
        if (!batch.Success)
        {
            var errorMessage = batch.ErrorMessage ?? "Failed to decode simulation batch.";
            await WriteSimulationBatchFailureAsync(requestId, errorMessage, token).ConfigureAwait(false);
            if (!batch.HasCompleteFrame)
            {
                throw new InvalidDataException(errorMessage);
            }

            return;
        }

        var active = await _session.SessionGate.RefreshAsync().ConfigureAwait(false);
        // Checked after the refresh, which records the keys a switch released, and even when inactive, so releases
        // sent during the switch still settle them.
        var interrupted = _session.RefusesSimulationAfterInterruption(batch.Events);
        if (!active)
        {
            Log.Debug("[SessionHandler] Rejected simulation batch {RequestId}: client session is not active", requestId);
            await WriteSimulationBatchFailureAsync(requestId, ClientSessionGate.InactiveMessage, token).ConfigureAwait(false);
            return;
        }

        if (interrupted)
        {
            Log.Information("[SessionHandler] Rejected simulation batch {RequestId}: it continues from input released by a session switch", requestId);
            await WriteSimulationBatchFailureAsync(requestId, ClientSessionGate.InterruptedMessage, token).ConfigureAwait(false);
            return;
        }

        var events = batch.Events;
        var startedAt = Stopwatch.GetTimestamp();

        // A batch can run for seconds; stop it the moment the session leaves the foreground.
        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(token, _session.SessionGate.InactiveToken);
        try
        {
            await _virtualDevice.SendEventsAsync(events, batchCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (batchCts.IsCancellationRequested)
        {
            Log.Information("[SessionHandler] Simulation batch {RequestId} stopped: client session left the foreground", requestId);
            await WriteSimulationBatchFailureAsync(requestId, ClientSessionGate.InactiveMessage, token).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogError(ex, "[SessionHandler] Simulation batch failed");
            await WriteSimulationBatchFailureAsync(requestId, ex.Message, token).ConfigureAwait(false);
            return;
        }

        var elapsedMilliseconds = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        using (await _session.WriterGate.EnterAsync(token).ConfigureAwait(false))
        {
            IpcMessageCodec.WriteSimulationBatchCompleted(_session.Writer, requestId, events.Count);
        }

        await _session.Stream.FlushAsync(token).ConfigureAwait(false);
        foreach (var inputEvent in events)
        {
            _security.LogSimulation(uid, pid, inputEvent.Type, inputEvent.Code, inputEvent.Value);
        }

        if (elapsedMilliseconds > SlowSimulationBatchThresholdMilliseconds)
        {
            Log.Warning(
                "[SessionHandler] Simulation batch acknowledgement was slow: RequestId={RequestId}, Events={EventCount}, ElapsedMs={ElapsedMs:F2}",
                requestId,
                events.Count,
                elapsedMilliseconds);
        }
    }

    private async Task WriteSimulationBatchFailureAsync(int requestId, string errorMessage, CancellationToken token)
    {
        using (await _session.WriterGate.EnterAsync(token).ConfigureAwait(false))
        {
            IpcMessageCodec.WriteRequestFailure(_session.Writer, IpcOpCode.SimulationBatchFailed, requestId, errorMessage);
        }

        await _session.Stream.FlushAsync(token).ConfigureAwait(false);
    }
}
