namespace CrossMacro.Daemon.Tests.Security;

public sealed class DaemonProcessHardeningTests
{
    [Fact]
    public void TryClearAmbientCapabilities_WhenClearSucceeds_ReturnsTrue()
    {
        var capabilities = new FakeAmbientCapabilities();

        Assert.True(DaemonProcessHardening.TryClearAmbientCapabilities(capabilities));
        Assert.Equal(1, capabilities.Calls);
    }

    [Fact]
    public void TryClearAmbientCapabilities_WhenClearFails_ReturnsFalseWithoutThrowing()
    {
        var capabilities = new FakeAmbientCapabilities { Errno = 22 };

        Assert.False(DaemonProcessHardening.TryClearAmbientCapabilities(capabilities));
        Assert.Equal(1, capabilities.Calls);
    }

    [Fact]
    public void TryClearAmbientCapabilities_WhenNativeCallThrows_ReturnsFalseWithoutThrowing()
    {
        var capabilities = new FakeAmbientCapabilities { Exception = new EntryPointNotFoundException("prctl") };

        Assert.False(DaemonProcessHardening.TryClearAmbientCapabilities(capabilities));
    }

    [Fact]
    public void LinuxAmbientCapabilities_ClearsTheAmbientSetOfTheCurrentProcess()
    {
        Assert.True(OperatingSystem.IsLinux());

        Assert.True(new LinuxAmbientCapabilities().TryClearAll(out var errno), $"prctl errno {errno.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

        var ambient = File.ReadLines("/proc/self/status")
            .Single(line => line.StartsWith("CapAmb:", StringComparison.Ordinal))
            ["CapAmb:".Length..]
            .Trim();
        Assert.Equal("0000000000000000", ambient);
    }

    [Fact]
    public void Program_ClearsAmbientCapabilitiesBeforeCreatingThePolkitChecker()
    {
        var program = File.ReadAllText(Path.Combine(FindRepoRoot(), "src/CrossMacro.Daemon/Program.cs"));

        var clear = program.IndexOf("TryClearAmbientCapabilities", StringComparison.Ordinal);
        var polkit = program.IndexOf("new PolkitChecker", StringComparison.Ordinal);

        Assert.True(clear >= 0, "Program.Main must clear the ambient capability set.");
        Assert.True(polkit >= 0);
        Assert.True(clear < polkit, "The ambient set must be cleared before pkcheck can be spawned.");
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CrossMacro.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root from test output directory.");
    }

    private sealed class FakeAmbientCapabilities : IAmbientCapabilities
    {
        public int Errno { get; init; }
        public Exception? Exception { get; init; }
        public int Calls { get; private set; }

        public bool TryClearAll(out int errno)
        {
            Calls++;
            if (Exception is not null)
            {
                throw Exception;
            }

            errno = Errno;
            return Errno is 0;
        }
    }
}
