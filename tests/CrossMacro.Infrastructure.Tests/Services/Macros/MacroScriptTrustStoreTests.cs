using System.Globalization;

namespace CrossMacro.Infrastructure.Tests.Services.Macros;

public sealed class MacroScriptTrustStoreTests : IDisposable
{
    private static readonly DateTime FarFuture = new(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("crossmacro-trust-store-");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void Fingerprint_WhenStepsAreTheSame_IsStable()
    {
        var first = MacroScriptFingerprint.Compute(["shell \"echo hi\"", "tap A"]);
        var second = MacroScriptFingerprint.Compute(["shell \"echo hi\"", "tap A"]);

        _ = first.Should().Be(second).And.MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void Fingerprint_WhenAStepChangesOrMoves_Differs()
    {
        var original = MacroScriptFingerprint.Compute(["shell \"echo hi\"", "tap A"]);

        _ = MacroScriptFingerprint.Compute(["shell \"echo bye\"", "tap A"]).Should().NotBe(original);
        _ = MacroScriptFingerprint.Compute(["tap A", "shell \"echo hi\""]).Should().NotBe(original);
        _ = MacroScriptFingerprint.Compute(["shell \"echo hi\""]).Should().NotBe(original);
    }

    [Fact]
    public void Fingerprint_IgnoresWhatASaveAndReloadDoesNotKeep()
    {
        var original = MacroScriptFingerprint.Compute(["shell \"echo hi\"", "tap A"]);

        var normalized = MacroScriptFingerprint.Compute(["# note", "shell \"echo hi\"   ", "", "  ", "tap A\r\n"]);

        _ = normalized.Should().Be(original);
        _ = MacroScriptFingerprint.Compute(["a\r\nb"]).Should().Be(MacroScriptFingerprint.Compute(["a\nb"]));
    }

    [Fact]
    public void Fingerprint_DoesNotConfuseTwoStepsWithOneMultilineStep()
    {
        var twoSteps = MacroScriptFingerprint.Compute(["shell \"a\"", "shell \"b\""]);
        var oneStep = MacroScriptFingerprint.Compute(["shell \"a\"\nshell \"b\""]);

        _ = oneStep.Should().NotBe(twoSteps);
    }

    [Fact]
    public void Trust_PersistsAcrossInstances()
    {
        var fingerprint = Fingerprint("persisted");
        CreateStore().Trust(fingerprint);

        _ = CreateStore().IsTrusted(fingerprint, FarFuture).Should().BeTrue();
    }

    [Fact]
    public void IsTrusted_WhenFingerprintIsUnknownAndFileIsNewerThanTheRecord_IsFalse()
    {
        var store = CreateStore();

        _ = store.IsTrusted(Fingerprint("downloaded"), _clock.GetUtcNow().UtcDateTime.AddMinutes(1)).Should().BeFalse();
        _ = store.IsTrusted(Fingerprint("downloaded"), _clock.GetUtcNow().UtcDateTime).Should().BeFalse();
    }

    [Fact]
    public void IsTrusted_WhenFileIsOlderThanTheRecord_MigratesAndRemembersIt()
    {
        var fingerprint = Fingerprint("legacy");
        var store = CreateStore();
        store.EnsureInitialized();
        _clock.Advance(TimeSpan.FromDays(1));

        // The file predates the record by a day; a file written after the record was created does not qualify.
        _ = store.IsTrusted(fingerprint, _clock.GetUtcNow().UtcDateTime.AddDays(-2)).Should().BeTrue();
        _ = store.IsTrusted(Fingerprint("too new"), _clock.GetUtcNow().UtcDateTime).Should().BeFalse();

        // Remembered by content now, regardless of the file's timestamp.
        _ = CreateStore().IsTrusted(fingerprint, FarFuture).Should().BeTrue();
    }

    [Fact]
    public void EnsureInitialized_CreatesTheRecordWithItsCreationTime()
    {
        var store = CreateStore();

        store.EnsureInitialized();

        using var document = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        _ = document.RootElement.GetProperty("createdAt").GetDateTimeOffset().Should().Be(_clock.GetUtcNow());
        _ = document.RootElement.GetProperty("entries").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void IsTrusted_WhenTheRecordIsCorrupt_TrustsNothingAndDoesNotMigrateAgain()
    {
        var store = CreateStore();
        store.EnsureInitialized();
        File.WriteAllText(store.FilePath, "{ this is not json");
        _clock.Advance(TimeSpan.FromDays(1));

        var act = () => store.IsTrusted(Fingerprint("anything"), _clock.GetUtcNow().UtcDateTime.AddDays(-30));

        _ = act.Should().NotThrow();
        _ = store.IsTrusted(Fingerprint("anything"), _clock.GetUtcNow().UtcDateTime.AddDays(-30)).Should().BeFalse();
        _ = Directory.GetFiles(_directory.FullName, "*.corrupt").Should().ContainSingle();

        store.Trust(Fingerprint("saved"));
        _ = store.IsTrusted(Fingerprint("saved"), FarFuture).Should().BeTrue();
    }

    [Theory]
    [InlineData("{\"schemaVersion\":99,\"createdAt\":\"2025-01-01T00:00:00Z\",\"entries\":[]}")]
    [InlineData("null")]
    [InlineData("")]
    public void IsTrusted_WhenTheRecordIsUnusable_TrustsNothing(string content)
    {
        var store = CreateStore();
        store.EnsureInitialized();
        File.WriteAllText(store.FilePath, content);

        _ = store.IsTrusted(Fingerprint("x"), DateTime.UnixEpoch.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void IsTrusted_IgnoresMalformedEntriesInTheRecord()
    {
        var store = CreateStore();
        store.EnsureInitialized();
        File.WriteAllText(
            store.FilePath,
            $$"""{"schemaVersion":1,"createdAt":"2025-01-01T12:00:00Z","entries":[{"fingerprint":"not-a-hash","trustedAt":"2025-01-01T12:00:00Z"},{"fingerprint":"{{Fingerprint("ok")}}","trustedAt":"2025-01-01T12:00:00Z"}]}""");

        _ = store.IsTrusted(Fingerprint("ok"), FarFuture).Should().BeTrue();
        _ = store.IsTrusted("not-a-hash", FarFuture).Should().BeFalse();
    }

    [Fact]
    public void Trust_WhenOverTheCap_DropsTheOldestEntries()
    {
        var store = new MacroScriptTrustStore(_directory.FullName, _clock, maxEntries: 3);
        var fingerprints = Enumerable.Range(0, 5).Select(index => Fingerprint("script-" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        foreach (var fingerprint in fingerprints)
        {
            store.Trust(fingerprint);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        _ = store.IsTrusted(fingerprints[0], FarFuture).Should().BeFalse();
        _ = store.IsTrusted(fingerprints[1], FarFuture).Should().BeFalse();
        _ = fingerprints.Skip(2).Should().OnlyContain(fingerprint => store.IsTrusted(fingerprint, FarFuture));
    }

    [Fact]
    public void Trust_WritesTheRecordWithOwnerOnlyPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
            return;
        }

        var store = CreateStore();

        store.Trust(Fingerprint("private"));

        _ = File.GetUnixFileMode(store.FilePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        store.Trust(Fingerprint("private again"));
        _ = File.GetUnixFileMode(store.FilePath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public void Trust_WhenTheRecordCannotBeWritten_ReportsFailureTrustsNothingAndSucceedsOnRetry()
    {
        var blocker = Path.Combine(_directory.FullName, "blocked-config");
        File.WriteAllText(blocker, "a file where the config directory should be");
        var store = new MacroScriptTrustStore(blocker, _clock);
        var fingerprint = Fingerprint("unwritable");
        var createdAt = _clock.GetUtcNow();

        _ = store.Trust(fingerprint).Should().BeFalse();
        _ = store.IsTrusted(fingerprint, FarFuture).Should().BeFalse();

        // The failed attempt must not let a later retry re-trust files that are newer than the first attempt.
        _clock.Advance(TimeSpan.FromDays(1));
        File.Delete(blocker);
        _ = store.Trust(fingerprint).Should().BeTrue();

        _ = CreateStoreAt(blocker).IsTrusted(fingerprint, FarFuture).Should().BeTrue();
        using var document = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        _ = document.RootElement.GetProperty("createdAt").GetDateTimeOffset().Should().Be(createdAt);
    }

    [Fact]
    public async Task Trust_WhenStoresShareARecord_KeepsEveryStoresEntries()
    {
        // Two independent stores stand in for two processes; neither record exists yet, so creation overlaps too.
        var first = CreateStore();
        var second = CreateStore();
        var firstFingerprints = Enumerable.Range(0, 20).Select(index => Fingerprint("first-" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        var secondFingerprints = Enumerable.Range(0, 20).Select(index => Fingerprint("second-" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        using var barrier = new Barrier(2);

        Task<bool[]> RunAsync(MacroScriptTrustStore store, string[] fingerprints) => Task.Factory.StartNew(
            () =>
            {
                barrier.SignalAndWait();
                return fingerprints.Select(store.Trust).ToArray();
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        var results = await Task.WhenAll(RunAsync(first, firstFingerprints), RunAsync(second, secondFingerprints))
            .WaitAsync(TestTimeouts.Default * 2, TimeProvider.System, TestContext.Current.CancellationToken);

        _ = results.SelectMany(static outcome => outcome).Should().OnlyContain(static recorded => recorded);
        var reader = CreateStore();
        _ = firstFingerprints.Concat(secondFingerprints).Should().OnlyContain(fingerprint => reader.IsTrusted(fingerprint, FarFuture));
    }

    [Fact]
    public void IsTrusted_WhenACorruptRecordCannotBeReplaced_StaysFailClosedInsteadOfMigratingEverything()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Needs an owner-enforced read-only directory.");
            return;
        }

        var store = CreateStore();
        store.EnsureInitialized();
        File.WriteAllText(store.FilePath, "{ this is not json");
        _clock.Advance(TimeSpan.FromDays(1));
        var oldFile = _clock.GetUtcNow().UtcDateTime.AddDays(-30);
        File.SetUnixFileMode(_directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            _ = store.IsTrusted(Fingerprint("legacy"), oldFile).Should().BeFalse();
        }
        finally
        {
            File.SetUnixFileMode(_directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // The corrupt record is still the record: no fresh one was created that would migrate old files.
        _ = File.ReadAllText(store.FilePath).Should().Be("{ this is not json");
        _ = store.IsTrusted(Fingerprint("legacy"), oldFile).Should().BeFalse();
        _ = Directory.GetFiles(_directory.FullName, "*.corrupt").Should().ContainSingle();
    }

    private MacroScriptTrustStore CreateStoreAt(string configDirectory) => new(configDirectory, _clock);

    private MacroScriptTrustStore CreateStore() => new(_directory.FullName, _clock);

    private static string Fingerprint(string name) => MacroScriptFingerprint.Compute([name]);
}
