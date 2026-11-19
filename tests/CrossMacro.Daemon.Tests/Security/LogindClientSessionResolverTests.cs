namespace CrossMacro.Daemon.Tests.Security;

public sealed class LogindClientSessionResolverTests
{
    private sealed class FakeLogindApi : ILogindApi
    {
        public bool IsLogindRunning { get; init; } = true;
        public string? ProcessSession { get; init; }
        public uint? UserSliceOwner { get; init; }
        public string? DisplaySession { get; init; }
        public Dictionary<string, bool> ActiveSessions { get; } = [];
        public Exception? ThrowOnQuery { get; init; }

        public string? GetSessionOfProcess(int pid) => ThrowOnQuery is null ? ProcessSession : throw ThrowOnQuery;

        public uint? GetUserSliceOwner(int pid) => UserSliceOwner;

        public string? GetDisplaySession(uint uid) => DisplaySession;

        public bool IsSessionActiveOnSeat(string session) => ActiveSessions.GetValueOrDefault(session);
    }

    [Fact]
    public void Resolve_WhenNoLoginManagerRuns_ShouldAlwaysServeTheClient()
    {
        var resolver = new LogindClientSessionResolver(new FakeLogindApi { IsLogindRunning = false });

        var activity = resolver.Resolve(uid: 1000, pid: 42);

        Assert.NotNull(activity);
        Assert.True(activity.IsActive());
    }

    [Fact]
    public void Resolve_WhenProcessIsInASession_ShouldTrackThatSession()
    {
        var logind = new FakeLogindApi { ProcessSession = "4" };
        var resolver = new LogindClientSessionResolver(logind);

        var activity = resolver.Resolve(uid: 1000, pid: 42);

        Assert.NotNull(activity);
        Assert.False(activity.IsActive());
        logind.ActiveSessions["4"] = true;
        Assert.True(activity.IsActive());
        logind.ActiveSessions["4"] = false;
        Assert.False(activity.IsActive());
    }

    [Fact]
    public void Resolve_WhenProcessRunsUnderTheUsersServiceManager_ShouldTrackTheDisplaySession()
    {
        var logind = new FakeLogindApi { UserSliceOwner = 1000, DisplaySession = "3" };
        logind.ActiveSessions["3"] = true;
        var resolver = new LogindClientSessionResolver(logind);

        var activity = resolver.Resolve(uid: 1000, pid: 42);

        Assert.NotNull(activity);
        Assert.True(activity.IsActive());
    }

    [Fact]
    public void Resolve_WhenUserSliceBelongsToSomeoneElse_ShouldRefuse()
    {
        var resolver = new LogindClientSessionResolver(
            new FakeLogindApi { UserSliceOwner = 1001, DisplaySession = "3" });

        Assert.Null(resolver.Resolve(uid: 1000, pid: 42));
    }

    [Fact]
    public void Resolve_WhenProcessHasNoSessionAndUserHasNoDisplaySession_ShouldRefuse()
    {
        var resolver = new LogindClientSessionResolver(new FakeLogindApi { UserSliceOwner = 1000 });

        Assert.Null(resolver.Resolve(uid: 1000, pid: 42));
    }

    [Fact]
    public void Resolve_WhenProcessIsInNeitherSessionNorUserSlice_ShouldRefuse()
    {
        var resolver = new LogindClientSessionResolver(new FakeLogindApi { DisplaySession = "3" });

        Assert.Null(resolver.Resolve(uid: 1000, pid: 42));
    }

    [Theory]
    [InlineData(typeof(DllNotFoundException))]
    [InlineData(typeof(EntryPointNotFoundException))]
    public void Resolve_WhenLibsystemdIsMissingButLogindRuns_ShouldRefuse(Type exceptionType)
    {
        var resolver = new LogindClientSessionResolver(
            new FakeLogindApi { ThrowOnQuery = (Exception)Activator.CreateInstance(exceptionType)! });

        Assert.Null(resolver.Resolve(uid: 1000, pid: 42));
    }
}
