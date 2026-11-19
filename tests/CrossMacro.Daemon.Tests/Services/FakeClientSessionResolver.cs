namespace CrossMacro.Daemon.Tests.Services;

internal sealed class FakeClientSessionResolver(IClientSessionActivity? activity) : IClientSessionActivityResolver
{
    public int ResolveCalls { get; private set; }

    public IClientSessionActivity? Resolve(uint uid, int pid)
    {
        ResolveCalls++;
        return activity;
    }
}
