using CrossMacro.Daemon.Services.Devices;

namespace CrossMacro.Daemon.Tests.Services;

internal sealed class FakeVirtualDeviceManager : IVirtualDeviceManager
{
    public Exception? ThrowOnInitialConfigure { get; set; }
    public Exception? ThrowOnReconfigure { get; set; }
    public Exception? ThrowOnSendEvent { get; set; }
    public Exception? ThrowOnSendEvents { get; set; }
    public bool BlockSendEventsUntilCanceled { get; set; }
    public TaskCompletionSource SendEventsBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<(int Width, int Height)> ConfigureCalls { get; } = [];
    public List<(ushort Type, ushort Code, int Value)> SentEvents { get; } = [];
    private readonly HashSet<ushort> _pressedKeys = [];
    private readonly Lock _pressedKeysSync = new();

    public Task ConfigureAsync(int width, int height, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigureCalls.Add((width, height));

        if (width is 0 && height is 0 && ThrowOnInitialConfigure is not null)
        {
            throw ThrowOnInitialConfigure;
        }

        if ((width is not 0 || height is not 0) && ThrowOnReconfigure is not null)
        {
            throw ThrowOnReconfigure;
        }

        return Task.CompletedTask;
    }

    public Task SendEventAsync(ushort type, ushort code, int value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SentEvents.Add((type, code, value));
        TrackKeyState(type, code, value);

        if (ThrowOnSendEvent is not null)
        {
            throw ThrowOnSendEvent;
        }

        return Task.CompletedTask;
    }

    public async Task SendEventsAsync(IReadOnlyList<IpcSimulationRequest> events, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var inputEvent in events)
        {
            SentEvents.Add((inputEvent.Type, inputEvent.Code, inputEvent.Value));
            TrackKeyState(inputEvent.Type, inputEvent.Code, inputEvent.Value);
        }

        if (BlockSendEventsUntilCanceled)
        {
            _ = SendEventsBlocked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        if (ThrowOnSendEvents is not null)
        {
            throw ThrowOnSendEvents;
        }
    }

    public int ReleasePressedKeysCalls { get; private set; }

    public Task<IReadOnlyCollection<ushort>> ReleasePressedKeysAsync(CancellationToken cancellationToken = default)
    {
        lock (_pressedKeysSync)
        {
            ReleasePressedKeysCalls++;
            ushort[] released = [.. _pressedKeys];
            _pressedKeys.Clear();
            return Task.FromResult<IReadOnlyCollection<ushort>>(released);
        }
    }

    private void TrackKeyState(ushort type, ushort code, int value)
    {
        if (type != UInputNative.EV_KEY)
        {
            return;
        }

        lock (_pressedKeysSync)
        {
            _ = value is 0 ? _pressedKeys.Remove(code) : _pressedKeys.Add(code);
        }
    }
}
