namespace CrossMacro.Daemon.Tests.Services;

internal static class FakeClientSessions
{
    public static IClientSessionActivityResolver AlwaysActive { get; } = new FakeClientSessionResolver(new FakeClientSessionActivity());

    public static ClientSessionGate CreateAlwaysActiveGate() =>
        new(new FakeClientSessionActivity(), static () => Task.CompletedTask);
}
