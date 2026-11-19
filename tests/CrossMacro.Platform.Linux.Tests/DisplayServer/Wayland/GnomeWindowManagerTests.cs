using CrossMacro.Platform.Linux.DisplayServer.Wayland.Gnome;

namespace CrossMacro.Platform.Linux.Tests.DisplayServer.Wayland;

public sealed class GnomeWindowManagerTests
{
    [Fact]
    public async Task QueryOperations_WhenCancellationIsAlreadyRequested_CancelBeforeOpeningSessionBus()
    {
        await using var manager = new GnomeWindowManager();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetActiveWindowAsync(cancellation.Token));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetWindowsAsync(cancellation.Token));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetActiveWorkspaceAsync(cancellation.Token));
    }

    [Fact]
    public async Task WindowQuery_WhenExtensionIsNotInstalled_FailsBeforeOpeningSessionBus()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"crossmacro-missing-{Guid.NewGuid():N}");
        await using var manager = new GnomeWindowManager(
            missing,
            static () => throw new Xunit.Sdk.XunitException("The session bus must not be opened."));

        _ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => manager.GetWindowsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WindowQuery_RegistersTheRunningExecutableBeforeTheFirstTrackerCall()
    {
        using var extension = new TemporaryDirectory();
        await using var manager = new GnomeWindowManager(
            extension.Path,
            static () => throw new InvalidOperationException("session bus is unavailable"));

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.GetWindowsAsync(TestContext.Current.CancellationToken));

        var allowedClients = Path.Combine(extension.Path, GnomeAllowedClients.FileName);
        Assert.Equal(GnomeAllowedClients.ResolveCurrentExecutable(), Assert.Single(File.ReadAllLines(allowedClients)));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("crossmacro-gnome-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
