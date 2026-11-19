using CrossMacro.Infrastructure.Helpers;

namespace CrossMacro.Infrastructure.Tests.Helpers;

public sealed class PrivateDirectoryTests : IDisposable
{
    private const UnixFileMode WorldReadable = (UnixFileMode)0b111_101_101;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("crossmacro-private-dir-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Ensure_CreatesMissingDirectoryAndParentsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var leaf = Path.Combine(_root.FullName, "a", "b");

        PrivateDirectory.Ensure(leaf);

        _ = File.GetUnixFileMode(leaf).Should().Be(PrivateDirectory.Mode);
        _ = File.GetUnixFileMode(Path.Combine(_root.FullName, "a")).Should().Be(PrivateDirectory.Mode);
    }

    [Fact]
    public void Ensure_TightensExistingWorldReadableDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var existing = Path.Combine(_root.FullName, "config");
        _ = Directory.CreateDirectory(existing);
        File.SetUnixFileMode(existing, WorldReadable);

        PrivateDirectory.Ensure(existing);

        _ = File.GetUnixFileMode(existing).Should().Be(PrivateDirectory.Mode);
    }

    [Fact]
    public void Ensure_KeepsExistingFilesAndLeavesParentUntouched()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var existing = Path.Combine(_root.FullName, "config");
        _ = Directory.CreateDirectory(existing);
        File.SetUnixFileMode(existing, WorldReadable);
        var file = Path.Combine(existing, "settings.json");
        File.WriteAllText(file, "{}");
        var parentMode = File.GetUnixFileMode(_root.FullName);

        PrivateDirectory.Ensure(existing);

        _ = File.ReadAllText(file).Should().Be("{}");
        _ = File.GetUnixFileMode(_root.FullName).Should().Be(parentMode);
    }

    [Fact]
    public void Create_DoesNotChangeAnExistingDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var existing = Path.Combine(_root.FullName, "shared");
        _ = Directory.CreateDirectory(existing);
        File.SetUnixFileMode(existing, WorldReadable);

        PrivateDirectory.Create(existing);

        _ = File.GetUnixFileMode(existing).Should().Be(WorldReadable);
    }

    [Fact]
    public void Ensure_OnWindows_JustCreatesTheDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows only.");
            return;
        }

        var path = Path.Combine(_root.FullName, "win");

        PrivateDirectory.Ensure(path);

        _ = Directory.Exists(path).Should().BeTrue();
    }
}
