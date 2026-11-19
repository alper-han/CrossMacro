namespace CrossMacro.Daemon.Tests.Services;

internal sealed class FakeClientSessionActivity(bool active = true) : IClientSessionActivity
{
    private volatile bool _active = active;

    public string Description => "fake session";

    public bool Active
    {
        get => _active;
        set => _active = value;
    }

    public bool IsActive() => _active;
}
