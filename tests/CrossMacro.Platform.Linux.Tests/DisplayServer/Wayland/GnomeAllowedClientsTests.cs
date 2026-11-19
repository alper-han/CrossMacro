using CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;

namespace CrossMacro.Platform.Linux.Tests.DisplayServer.Wayland;

public sealed class GnomeAllowedClientsTests : IDisposable
{
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"crossmacro-allowed-clients-{Guid.NewGuid():N}");
    private readonly string _filePath;

    public GnomeAllowedClientsTests()
    {
        _ = Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, GnomeAllowedClients.FileName);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Register_ShouldCreateFileWithOwnPathAndPrivateMode_WhenMissing()
    {
        var changed = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI");

        Assert.True(changed);
        Assert.Equal("/opt/crossmacro/CrossMacro.UI\n", File.ReadAllText(_filePath));
        Assert.Equal(PrivateMode, File.GetUnixFileMode(_filePath));
    }

    [Fact]
    public void Register_ShouldPreserveExistingEntriesAndAppendNewPath()
    {
        File.WriteAllText(_filePath, "/usr/bin/crossmacro\n/home/u/CrossMacro.AppImage\n");

        var changed = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI");

        Assert.True(changed);
        Assert.Equal(
            ["/usr/bin/crossmacro", "/home/u/CrossMacro.AppImage", "/opt/crossmacro/CrossMacro.UI"],
            File.ReadAllLines(_filePath));
    }

    [Fact]
    public async Task Register_WhenClientsStartTogether_PreservesEveryDistinctExecutable()
    {
        var paths = Enumerable.Range(0, GnomeAllowedClients.MaxEntries)
            .Select(i => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/opt/install-{i}/CrossMacro.UI"))
            .ToArray();
        using var start = new Barrier(paths.Length);
        var writes = paths.Select(path => Task.Factory.StartNew(
            () =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(5)));
                _ = GnomeAllowedClients.Register(_filePath, path);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default));

        await Task.WhenAll(writes);

        Assert.Equal(paths, File.ReadAllLines(_filePath).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(PrivateMode, File.GetUnixFileMode(_filePath));
    }

    [Fact]
    public void Register_ShouldBeIdempotent_WhenPathAlreadyListed()
    {
        _ = GnomeAllowedClients.Register(_filePath, "/usr/bin/crossmacro");
        _ = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI");
        var before = File.ReadAllText(_filePath);

        var changed = GnomeAllowedClients.Register(_filePath, "/usr/bin/crossmacro");

        Assert.False(changed);
        Assert.Equal(before, File.ReadAllText(_filePath));
    }

    [Fact]
    public void Register_ShouldCapEntriesKeepingTheMostRecent()
    {
        for (var i = 0; i < GnomeAllowedClients.MaxEntries + 3; i++)
        {
            _ = GnomeAllowedClients.Register(_filePath, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/opt/install-{i}/CrossMacro.UI"));
        }

        var lines = File.ReadAllLines(_filePath);

        Assert.Equal(GnomeAllowedClients.MaxEntries, lines.Length);
        Assert.Equal("/opt/install-3/CrossMacro.UI", lines[0]);
        Assert.Equal($"/opt/install-{GnomeAllowedClients.MaxEntries + 2}/CrossMacro.UI", lines[^1]);
    }

    [Fact]
    public void Register_ShouldDropInvalidAndDuplicateLines_WhenRewriting()
    {
        File.WriteAllText(_filePath, "# comment\n\nrelative/path\n/usr/bin/crossmacro\n/usr/bin/crossmacro\n");

        _ = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI");

        Assert.Equal(["/usr/bin/crossmacro", "/opt/crossmacro/CrossMacro.UI"], File.ReadAllLines(_filePath));
    }

    [Fact]
    public void Register_ShouldStripDeletedSuffixFromReplacedBinaries()
    {
        var changed = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI (deleted)");

        Assert.True(changed);
        Assert.Equal("/opt/crossmacro/CrossMacro.UI\n", File.ReadAllText(_filePath));
    }

    [Theory]
    [InlineData("relative/CrossMacro.UI")]
    [InlineData("/opt/evil\n/usr/bin/injected")]
    [InlineData("/opt/evil\r/usr/bin/injected")]
    public void Register_ShouldRejectPathsThatCannotBeListed(string executablePath)
    {
        var changed = GnomeAllowedClients.Register(_filePath, executablePath);

        Assert.False(changed);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void Register_ShouldRestorePrivateMode_WhenListedPathFileIsTooPermissive()
    {
        File.WriteAllText(_filePath, "/usr/bin/crossmacro\n");
        File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var changed = GnomeAllowedClients.Register(_filePath, "/usr/bin/crossmacro");

        Assert.False(changed);
        Assert.Equal(PrivateMode, File.GetUnixFileMode(_filePath));
    }

    [Fact]
    public void Register_ShouldReplaceThePreviousFileWithPrivateModeAndLeaveNoTemporaryFiles()
    {
        File.WriteAllText(_filePath, "/usr/bin/crossmacro\n");
        File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        _ = GnomeAllowedClients.Register(_filePath, "/opt/crossmacro/CrossMacro.UI");

        Assert.Equal(PrivateMode, File.GetUnixFileMode(_filePath));
        Assert.Equal([_filePath], Directory.GetFileSystemEntries(_directory));
    }
}
