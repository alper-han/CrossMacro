using CrossMacro.Daemon.Services.Input;

namespace CrossMacro.Daemon.Services.Sessions;

internal sealed class DaemonProtocolSession(
    BinaryReader reader,
    BinaryWriter writer,
    Stream stream,
    int maxBufferedCaptureEvents,
    ClientSessionGate sessionGate,
    IOrderedWriteGateObserver? writerGateObserver = null)
{
    public ClientSessionGate SessionGate { get; } = sessionGate ?? throw new ArgumentNullException(nameof(sessionGate));

    public BinaryReader Reader { get; } = reader;

    public BinaryWriter Writer { get; } = writer;

    public Stream Stream { get; } = stream;

    public OrderedWriteGate WriterGate { get; } = new OrderedWriteGate(writerGateObserver);

    public CaptureForwardingCoordinator CaptureForwarding { get; } = new CaptureForwardingCoordinator(maxBufferedCaptureEvents, sessionGate);

    public bool Disconnected { get; private set; }

    // Keys and buttons the daemon released for the client when its session left the foreground. The client still
    // believes they are held.
    private readonly HashSet<ushort> _interruptedKeys = [];
    private readonly Lock _interruptedKeysSync = new();

    public void WriteInputEvent(UInputNative.input_event inputEvent)
    {
        DaemonInputEventEncoder.Write(Writer, inputEvent);
    }

    public void MarkDisconnected()
    {
        Disconnected = true;
    }

    /// <summary>Records keys and buttons the daemon released for the client when its session left the foreground.</summary>
    public void RememberInterruptedKeys(IReadOnlyCollection<ushort> releasedCodes)
    {
        ArgumentNullException.ThrowIfNull(releasedCodes);
        lock (_interruptedKeysSync)
        {
            _interruptedKeys.UnionWith(releasedCodes);
        }
    }

    /// <summary>
    /// Whether the events would continue from keys or buttons the daemon released behind the client's back, for
    /// example the C of a Ctrl+C whose Ctrl was released during a session switch. Releases always pass and settle
    /// the matching key, so a client that cleans up after the refusal is served normally again.
    /// </summary>
    public bool RefusesSimulationAfterInterruption(IReadOnlyList<IpcSimulationRequest> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        lock (_interruptedKeysSync)
        {
            if (_interruptedKeys.Count is 0)
            {
                return false;
            }

            var onlyReleases = true;
            foreach (var inputEvent in events)
            {
                if (inputEvent is { Type: UInputNative.EV_KEY, Value: 0 })
                {
                    _ = _interruptedKeys.Remove(inputEvent.Code);
                }
                else if (inputEvent.Type != UInputNative.EV_SYN)
                {
                    onlyReleases = false;
                }
            }

            return !onlyReleases && _interruptedKeys.Count > 0;
        }
    }
}
