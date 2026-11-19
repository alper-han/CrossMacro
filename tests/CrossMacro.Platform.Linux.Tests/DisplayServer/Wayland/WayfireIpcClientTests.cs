using System.Buffers.Binary;
using System.Text.Json;

namespace CrossMacro.Platform.Linux.Tests.DisplayServer.Wayland;


public sealed class WayfireIpcClientTests
{
    private static readonly TimeSpan SocketOperationTimeout = TimeSpan.FromSeconds(2);

    private const uint SelfUid = 1000;
    private const uint ForeignUid = 1001;

    private static WayfireSocketFileIdentity? OwnedBySelf(string _) => new(SelfUid, IsSymbolicLink: false);

    [Fact]
    public void ReadFileIdentity_ShouldReportOwnerAndSymbolicLinkWithoutFollowing()
    {
        var directory = Directory.CreateTempSubdirectory("cm-wf-id-").FullName;
        try
        {
            var target = Path.Combine(directory, "target");
            var link = Path.Combine(directory, "link");
            File.WriteAllText(target, string.Empty);
            File.CreateSymbolicLink(link, target);

            var targetIdentity = WayfireIpcClient.ReadFileIdentity(target);
            var linkIdentity = WayfireIpcClient.ReadFileIdentity(link);

            Assert.Equal(new WayfireSocketFileIdentity(LinuxStatx.EffectiveUserId(), IsSymbolicLink: false), targetIdentity);
            Assert.Equal(new WayfireSocketFileIdentity(LinuxStatx.EffectiveUserId(), IsSymbolicLink: true), linkIdentity);
            Assert.Null(WayfireIpcClient.ReadFileIdentity(Path.Combine(directory, "missing")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_ShouldPreferWayfireSocketEnvironmentVariable()
    {
        const string envSocket = "/tmp/wayfire-env.socket";

        using var client = new WayfireIpcClient(
            key => key is "WAYFIRE_SOCKET" ? envSocket : null,
            path => string.Equals(path, envSocket, StringComparison.Ordinal),
            _ => false,
            (_, _) => [],
            path => string.Equals(path, envSocket, StringComparison.Ordinal),
            OwnedBySelf,
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(envSocket, client.SocketPath);
    }

    [Fact]
    public void Constructor_ShouldFallbackToRuntimeAndTmpCandidates()
    {
        const string runtimeDir = "/run/user/1000";
        const string runtimeStaleSocket = "/run/user/1000/wayfire-wayland-1.socket";
        var tempDir = Path.GetTempPath();
        var tmpSocket = Path.Combine(tempDir, "wayfire-wayland-2.socket");

        var callOrder = new List<string>();
        using var client = new WayfireIpcClient(
            key => key switch
            {
                "WAYFIRE_SOCKET" => null,
                "XDG_RUNTIME_DIR" => runtimeDir,
                _ => null,
            },
            (string path) => string.Equals(path, runtimeStaleSocket, StringComparison.Ordinal) || string.Equals(path, tmpSocket, StringComparison.Ordinal),
            (string directory) => string.Equals(directory, runtimeDir, StringComparison.Ordinal) || string.Equals(directory, tempDir, StringComparison.Ordinal),
            (string directory, string _) =>
            {
                if (string.Equals(directory, runtimeDir, StringComparison.Ordinal))
                {
                    return [runtimeStaleSocket];
                }

                if (string.Equals(directory, tempDir, StringComparison.Ordinal))
                {
                    return [tmpSocket];
                }

                return [];
            },
            (string path) =>
            {
                callOrder.Add($"connect:{path}");
                return string.Equals(path, tmpSocket, StringComparison.Ordinal);
            },
            OwnedBySelf,
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(tmpSocket, client.SocketPath);
        Assert.Equal(
            [
                $"connect:{runtimeStaleSocket}",
                $"connect:{tmpSocket}",
            ],
            callOrder);
    }

    [Fact]
    public void Constructor_ShouldFallbackToTempCandidatesWhenRuntimeDirMissing()
    {
        var tempDir = Path.GetTempPath();
        var tmpSocket = Path.Combine(tempDir, "wayfire-wayland-3.socket");

        var checkedDirectories = new List<string>();

        using var client = new WayfireIpcClient(
            _ => null,
            (string path) => string.Equals(path, tmpSocket, StringComparison.Ordinal),
            (string directory) => string.Equals(directory, tempDir, StringComparison.Ordinal),
            (string directory, string _) =>
            {
                checkedDirectories.Add(directory);
                return string.Equals(directory, tempDir, StringComparison.Ordinal) ? [tmpSocket] : [];
            },
            (string path) => string.Equals(path, tmpSocket, StringComparison.Ordinal),
            OwnedBySelf,
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(tmpSocket, client.SocketPath);
        Assert.Equal([tempDir], checkedDirectories);
    }

    [Fact]
    public void Constructor_ShouldSkipStaleSocketAndPickConnectableCandidate()
    {
        const string runtimeDir = "/run/user/1000";
        const string staleSocket = "/run/user/1000/wayfire-wayland-1.socket";
        const string liveSocket = "/run/user/1000/wayfire-wayland-2.socket";

        using var client = new WayfireIpcClient(
            key => key switch
            {
                "WAYFIRE_SOCKET" => null,
                "XDG_RUNTIME_DIR" => runtimeDir,
                _ => null,
            },
            path => path is staleSocket or liveSocket,
            directory => string.Equals(directory, runtimeDir, StringComparison.Ordinal),
            (_, _) => [staleSocket, liveSocket],
            path => string.Equals(path, liveSocket, StringComparison.Ordinal),
            OwnedBySelf,
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(liveSocket, client.SocketPath);
    }

    [Fact]
    public void Constructor_ShouldFallbackWhenWayfireSocketEnvIsStale()
    {
        const string runtimeDir = "/run/user/1000";
        const string staleEnvSocket = "/tmp/wayfire-wayland-stale.socket";
        const string liveRuntimeSocket = "/run/user/1000/wayfire-wayland-3.socket";

        using var client = new WayfireIpcClient(
            key => key switch
            {
                "WAYFIRE_SOCKET" => staleEnvSocket,
                "XDG_RUNTIME_DIR" => runtimeDir,
                _ => null,
            },
            path => path is staleEnvSocket or liveRuntimeSocket,
            directory => string.Equals(directory, runtimeDir, StringComparison.Ordinal),
            (_, _) => [liveRuntimeSocket],
            path => string.Equals(path, liveRuntimeSocket, StringComparison.Ordinal),
            OwnedBySelf,
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(liveRuntimeSocket, client.SocketPath);
    }

    [Fact]
    public void Constructor_ShouldSkipForeignOwnedTempCandidateAndAcceptOwnTempCandidate()
    {
        var tempDir = Path.GetTempPath();
        var foreignSocket = Path.Combine(tempDir, "wayfire-wayland-1.socket");
        var ownSocket = Path.Combine(tempDir, "wayfire-wayland-2.socket");
        var connectAttempts = new List<string>();

        using var client = new WayfireIpcClient(
            _ => null,
            path => path is not null,
            directory => string.Equals(directory, tempDir, StringComparison.Ordinal),
            (_, _) => [foreignSocket, ownSocket],
            path =>
            {
                connectAttempts.Add(path);
                return true;
            },
            path => new WayfireSocketFileIdentity(string.Equals(path, foreignSocket, StringComparison.Ordinal) ? ForeignUid : SelfUid, IsSymbolicLink: false),
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(ownSocket, client.SocketPath);
        Assert.Equal([ownSocket], connectAttempts);
    }

    [Fact]
    public void Constructor_ShouldBeUnavailableWhenOnlyForeignOwnedCandidatesExist()
    {
        var tempDir = Path.GetTempPath();
        var foreignSocket = Path.Combine(tempDir, "wayfire-wayland-1.socket");
        var connectAttempts = new List<string>();

        using var client = new WayfireIpcClient(
            _ => null,
            _ => true,
            directory => string.Equals(directory, tempDir, StringComparison.Ordinal),
            (_, _) => [foreignSocket],
            path =>
            {
                connectAttempts.Add(path);
                return true;
            },
            _ => new WayfireSocketFileIdentity(ForeignUid, IsSymbolicLink: false),
            SelfUid);

        Assert.False(client.IsAvailable);
        Assert.Null(client.SocketPath);
        Assert.Empty(connectAttempts);
    }

    [Fact]
    public void Constructor_ShouldSkipSymbolicLinkInTempDirectoryEvenWhenOwnedBySelf()
    {
        var tempDir = Path.GetTempPath();
        var linkSocket = Path.Combine(tempDir, "wayfire-wayland-1.socket");
        var realSocket = Path.Combine(tempDir, "wayfire-wayland-2.socket");

        using var client = new WayfireIpcClient(
            _ => null,
            _ => true,
            directory => string.Equals(directory, tempDir, StringComparison.Ordinal),
            (_, _) => [linkSocket, realSocket],
            _ => true,
            path => new WayfireSocketFileIdentity(SelfUid, IsSymbolicLink: string.Equals(path, linkSocket, StringComparison.Ordinal)),
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(realSocket, client.SocketPath);
    }

    [Fact]
    public void Constructor_ShouldSkipForeignOwnedRuntimeDirectoryCandidate()
    {
        const string runtimeDir = "/run/user/1000";
        const string foreignSocket = "/run/user/1000/wayfire-wayland-1.socket";

        using var client = new WayfireIpcClient(
            key => key is "XDG_RUNTIME_DIR" ? runtimeDir : null,
            _ => true,
            directory => string.Equals(directory, runtimeDir, StringComparison.Ordinal),
            (_, _) => [foreignSocket],
            _ => true,
            _ => new WayfireSocketFileIdentity(ForeignUid, IsSymbolicLink: false),
            SelfUid);

        Assert.False(client.IsAvailable);
    }

    [Fact]
    public void Constructor_ShouldRejectForeignOwnedWayfireSocketEnvironmentPath()
    {
        const string envSocket = "/tmp/wayfire-env.socket";

        using var client = new WayfireIpcClient(
            key => key is "WAYFIRE_SOCKET" ? envSocket : null,
            _ => true,
            _ => false,
            (_, _) => [],
            _ => true,
            _ => new WayfireSocketFileIdentity(ForeignUid, IsSymbolicLink: false),
            SelfUid);

        Assert.False(client.IsAvailable);
    }

    [Fact]
    public void Constructor_ShouldRejectCandidateWhenOwnershipCannotBeRead()
    {
        const string envSocket = "/tmp/wayfire-env.socket";

        using var client = new WayfireIpcClient(
            key => key is "WAYFIRE_SOCKET" ? envSocket : null,
            _ => true,
            _ => false,
            (_, _) => [],
            _ => true,
            _ => null,
            SelfUid);

        Assert.False(client.IsAvailable);
    }

    [Fact]
    public void Constructor_ShouldAcceptSymbolicLinkWayfireSocketEnvironmentPathOwnedBySelf()
    {
        const string envSocket = "/home/user/.config/wayfire.socket";

        using var client = new WayfireIpcClient(
            key => key is "WAYFIRE_SOCKET" ? envSocket : null,
            _ => true,
            _ => false,
            (_, _) => [],
            _ => true,
            _ => new WayfireSocketFileIdentity(SelfUid, IsSymbolicLink: true),
            SelfUid);

        Assert.True(client.IsAvailable);
        Assert.Equal(envSocket, client.SocketPath);
    }

    [Fact]
    public void Constructor_ShouldAcceptRealSocketOwnedByCurrentUserUsingSystemOwnershipCheck()
    {
        var socketPath = TestSocketPaths.CreateShort("cm-wf-own");
        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            server.Bind(new UnixDomainSocketEndPoint(socketPath));
            server.Listen(1);

            using var client = new WayfireIpcClient(
                key => key is "WAYFIRE_SOCKET" ? socketPath : null,
                File.Exists,
                Directory.Exists,
                Directory.GetFiles,
                _ => true,
                WayfireIpcClient.ReadFileIdentity,
                LinuxStatx.EffectiveUserId());

            Assert.True(client.IsAvailable);
            Assert.Equal(socketPath, client.SocketPath);
        }
        finally
        {
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
    }

    [Fact]
    public async Task SendRequestAsync_ShouldUseLengthPrefixedJsonProtocol()
    {
        var socketPath = $"/tmp/cm-wf-{Guid.NewGuid():N}.sock";

        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            server.Bind(new UnixDomainSocketEndPoint(socketPath));
            server.Listen(1);

            using var timeoutCts = new CancellationTokenSource(SocketOperationTimeout);
            var serverTask = Task.Run(async () =>
            {
                using var connection = await server.AcceptAsync(timeoutCts.Token);
                var requestPayload = await ReadFramedMessageAsync(connection, timeoutCts.Token);

                const string responsePayload = "{\"result\":\"ok\"}";
                await WriteFramedMessageAsync(connection, responsePayload, timeoutCts.Token);

                return requestPayload;
            });

            using var client = new WayfireIpcClient(
                key => key is "WAYFIRE_SOCKET" ? socketPath : null,
                path => string.Equals(path, socketPath, StringComparison.Ordinal),
                _ => false,
                (_, _) => [],
                path => string.Equals(path, socketPath, StringComparison.Ordinal),
                OwnedBySelf,
                SelfUid);

            var response = await client.SendRequestAsync("window-rules/get_cursor_position", timeoutCts.Token).WaitAsync(SocketOperationTimeout, TimeProvider.System, timeoutCts.Token);
            var requestPayload = await serverTask.WaitAsync(SocketOperationTimeout, TimeProvider.System, CancellationToken.None);

            Assert.Equal("{\"result\":\"ok\"}", response);

            using var requestDoc = JsonDocument.Parse(requestPayload);
            Assert.Equal("window-rules/get_cursor_position", requestDoc.RootElement.GetProperty("method").GetString());
            Assert.True(requestDoc.RootElement.TryGetProperty("data", out var dataElement));
            Assert.Equal(JsonValueKind.Object, dataElement.ValueKind);
        }
        finally
        {
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData((4 * 1024 * 1024) + 1)]
    public async Task SendRequestAsync_ShouldFailClosedForInvalidResponseLength(int invalidResponseLength)
    {
        var socketPath = TestSocketPaths.CreateShort("cm-wayfire");
        using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeoutCts = new CancellationTokenSource(SocketOperationTimeout);

        try
        {
            server.Bind(new UnixDomainSocketEndPoint(socketPath));
            server.Listen(1);

            var serverTask = Task.Run(async () =>
            {
                using var connection = await server.AcceptAsync(timeoutCts.Token);
                var requestHeader = new byte[4];
                await ReadExactAsync(connection, requestHeader, timeoutCts.Token);
                var requestPayload = new byte[BinaryPrimitives.ReadInt32LittleEndian(requestHeader)];
                await ReadExactAsync(connection, requestPayload, timeoutCts.Token);

                var responseHeader = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(responseHeader, invalidResponseLength);
                await WriteAllAsync(connection, responseHeader, timeoutCts.Token);
            }, timeoutCts.Token);

            using var client = new WayfireIpcClient(
                key => key is "WAYFIRE_SOCKET" ? socketPath : null,
                path => string.Equals(path, socketPath, StringComparison.Ordinal),
                _ => false,
                (_, _) => [],
                path => string.Equals(path, socketPath, StringComparison.Ordinal),
                OwnedBySelf,
                SelfUid);

            var response = await client.SendRequestAsync("window-rules/get_cursor_position", timeoutCts.Token);

            Assert.Null(response);
            await serverTask;
        }
        finally
        {
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
    }

    private static async Task<string> ReadFramedMessageAsync(Socket socket, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await ReadExactAsync(socket, header, cancellationToken);
        int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);

        var payload = new byte[payloadLength];
        await ReadExactAsync(socket, payload, cancellationToken);
        return Encoding.UTF8.GetString(payload);
    }

    private static async Task WriteFramedMessageAsync(Socket socket, string payload, CancellationToken cancellationToken)
    {
        var data = Encoding.UTF8.GetBytes(payload);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);

        await WriteAllAsync(socket, header, cancellationToken);
        await WriteAllAsync(socket, data, cancellationToken);
    }

    private static async Task ReadExactAsync(Socket socket, byte[] buffer, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int chunk = await socket.ReceiveAsync(buffer.AsMemory(read), SocketFlags.None, cancellationToken);
            if (chunk <= 0)
            {
                throw new IOException("Unexpected EOF.");
            }

            read += chunk;
        }
    }

    private static async Task WriteAllAsync(Socket socket, byte[] buffer, CancellationToken cancellationToken)
    {
        int written = 0;
        while (written < buffer.Length)
        {
            int chunk = await socket.SendAsync(buffer.AsMemory(written), SocketFlags.None, cancellationToken);
            if (chunk <= 0)
            {
                throw new IOException("Failed to write payload.");
            }

            written += chunk;
        }
    }
}
