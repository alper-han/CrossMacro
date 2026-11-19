using CrossMacro.Infrastructure.Helpers;
namespace CrossMacro.Infrastructure.Tests.Helpers;

public sealed class FileBackedJsonStorageTests
{
    [Fact]
    public async Task WriteAndRead_RoundTripsGeneratedJsonAndLeavesNoTemporaryFile()
    {
        var directory = Directory.CreateTempSubdirectory("crossmacro-json-storage-");
        try
        {
            var filePath = Path.Combine(directory.FullName, "nested", "settings.json");
            var expected = new HotkeySettings
            {
                RecordingHotkey = "Ctrl+Alt+R",
                PlaybackHotkey = "Ctrl+Alt+P",
            };

            FileBackedJsonStorage.Write(filePath, expected, CrossMacroJsonContext.Default.HotkeySettings);

            var actual = FileBackedJsonStorage.Read(filePath, CrossMacroJsonContext.Default.HotkeySettings);
            _ = actual.Should().NotBeNull();
            _ = actual.RecordingHotkey.Should().Be(expected.RecordingHotkey);
            _ = actual.PlaybackHotkey.Should().Be(expected.PlaybackHotkey);

            await FileBackedJsonStorage.WriteAsync(
                filePath,
                expected,
                CrossMacroJsonContext.Default.HotkeySettings,
                TestContext.Current.CancellationToken);

            var asyncActual = await FileBackedJsonStorage.ReadAsync(
                filePath,
                CrossMacroJsonContext.Default.HotkeySettings,
                TestContext.Current.CancellationToken);
            _ = asyncActual.Should().NotBeNull();
            _ = asyncActual.RecordingHotkey.Should().Be(expected.RecordingHotkey);
            _ = asyncActual.PlaybackHotkey.Should().Be(expected.PlaybackHotkey);
            _ = Directory.EnumerateFiles(directory.FullName, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Write_CreatesOwnerOnlyFileInOwnerOnlyDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var directory = Directory.CreateTempSubdirectory("crossmacro-json-storage-");
        try
        {
            var nested = Path.Combine(directory.FullName, "nested");
            var syncPath = Path.Combine(nested, "sync.json");
            var asyncPath = Path.Combine(nested, "async.json");

            FileBackedJsonStorage.Write(syncPath, new HotkeySettings(), CrossMacroJsonContext.Default.HotkeySettings);
            await FileBackedJsonStorage.WriteAsync(asyncPath, new HotkeySettings(), CrossMacroJsonContext.Default.HotkeySettings, TestContext.Current.CancellationToken);
            await FileBackedJsonStorage.WriteAsync(asyncPath, new HotkeySettings(), CrossMacroJsonContext.Default.HotkeySettings, TestContext.Current.CancellationToken);

            _ = File.GetUnixFileMode(syncPath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            _ = File.GetUnixFileMode(asyncPath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            _ = File.GetUnixFileMode(nested).Should().Be(PrivateDirectory.Mode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_WhenFileIsWorldReadable_ReplacesItWithOwnerOnlyPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var directory = Directory.CreateTempSubdirectory("crossmacro-json-storage-");
        try
        {
            var filePath = Path.Combine(directory.FullName, "settings.json");
            await File.WriteAllTextAsync(filePath, "{}", TestContext.Current.CancellationToken);
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            await FileBackedJsonStorage.WriteAsync(filePath, new HotkeySettings(), CrossMacroJsonContext.Default.HotkeySettings, TestContext.Current.CancellationToken);

            _ = File.GetUnixFileMode(filePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
