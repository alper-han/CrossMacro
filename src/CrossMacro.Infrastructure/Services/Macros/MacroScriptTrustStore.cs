using CrossMacro.Infrastructure.Persistence.Macros;

namespace CrossMacro.Infrastructure.Services.Macros;

/// <summary>
/// The local record of macro scripts whose shell steps may run on this computer.
/// </summary>
/// <remarks>
/// A script becomes trusted when CrossMacro itself saves it (editor, recorder), or, once, when a macro file
/// that predates the record is first checked (migration: the file is not newer than the record's creation).
/// Everything else - a macro downloaded or copied in from elsewhere - stays untrusted until it is opened in the
/// editor and saved. The record holds only script fingerprints, lives in the global config directory with
/// owner-only permissions, and is read afresh on every operation so the GUI, the CLI and the background
/// runtime, which are separate processes, always agree. Reads of an intact record take no lock; creating,
/// repairing or adding to it rereads and rewrites it under <see cref="FileUpdateLock"/>, so one process never
/// overwrites another's entries.
/// </remarks>
public sealed class MacroScriptTrustStore
{
    internal const int DefaultMaxEntries = 10_000;
    private const int FingerprintLength = 64;
    private const long MaxFileBytes = 16L * 1024 * 1024;

    private readonly TimeProvider _timeProvider;
    private readonly int _maxEntries;
    private readonly Lock _gate = new();
    private DateTimeOffset? _unpersistedCreatedAt;

    public MacroScriptTrustStore(string configDirectory, TimeProvider? timeProvider = null)
        : this(configDirectory, timeProvider, DefaultMaxEntries)
    {
    }

    internal MacroScriptTrustStore(string configDirectory, TimeProvider? timeProvider, int maxEntries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        FilePath = Path.Combine(configDirectory, ConfigFileNames.TrustedMacroScripts);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxEntries = maxEntries;
    }

    internal string FilePath { get; }

    /// <summary>Creates the record when it does not exist yet. Call early so its creation time approximates the upgrade.</summary>
    public void EnsureInitialized()
    {
        lock (_gate)
        {
            _ = Load();
        }
    }

    /// <summary>
    /// Whether the script may run its shell steps. An unknown script is still trusted, and remembered, when the
    /// macro file is not newer than the record itself (it existed before trust was tracked).
    /// </summary>
    /// <param name="fingerprint">The <see cref="MacroScriptFingerprint"/> of the loaded script.</param>
    /// <param name="fileTimestampUtc">The newer of the file's last-write and creation time.</param>
    public bool IsTrusted(string fingerprint, DateTime fileTimestampUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        lock (_gate)
        {
            var state = Load();
            if (state.Contains(fingerprint))
            {
                return true;
            }

            var timestamp = new DateTimeOffset(DateTime.SpecifyKind(fileTimestampUtc, DateTimeKind.Utc));
            if (timestamp >= state.CreatedAt)
            {
                return false;
            }

            // Remembering the migrated script is best effort: the file still predates the record next time.
            return Record(fingerprint, timestamp) is not RecordResult.NotEligible;
        }
    }

    /// <summary>Records that CrossMacro saved a script with this fingerprint on this computer.</summary>
    /// <returns>False when the record could not be updated, so the script is not (durably) trusted.</returns>
    public bool Trust(string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        lock (_gate)
        {
            return Load().Contains(fingerprint)
                || Record(fingerprint, migratedFileTimestamp: null) is RecordResult.Recorded or RecordResult.AlreadyRecorded;
        }
    }

    private enum RecordResult
    {
        Recorded,
        AlreadyRecorded,
        NotEligible,
        Failed,
    }

    private enum FileStatus
    {
        Valid,
        Missing,
        Corrupt,
        Unreadable,
    }

    private readonly record struct Snapshot(FileStatus Status, TrustState? State, Exception? Error);

    /// <summary>Adds the fingerprint to the record as it is now, rereading it under the cross-process lock.</summary>
    /// <param name="migratedFileTimestamp">Set when the fingerprint may only be added because the file predates the record.</param>
    private RecordResult Record(string fingerprint, DateTimeOffset? migratedFileTimestamp)
    {
        try
        {
            using var updateLock = FileUpdateLock.Acquire(FilePath);
            var state = LoadLocked(out var canWrite);
            if (state.Contains(fingerprint))
            {
                return RecordResult.AlreadyRecorded;
            }

            if (migratedFileTimestamp is { } timestamp && timestamp >= state.CreatedAt)
            {
                return RecordResult.NotEligible;
            }

            if (!canWrite)
            {
                return RecordResult.Failed;
            }

            state.Entries.Add(new PersistedTrustedMacroScript
            {
                Fingerprint = fingerprint,
                TrustedAt = _timeProvider.GetUtcNow(),
            });
            state.Trim(_maxEntries);
            return TryWrite(state) ? RecordResult.Recorded : RecordResult.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not update the trusted macro script record {Path}", FilePath);
            return RecordResult.Failed;
        }
    }

    /// <summary>The current record without locking while it is intact; a missing or corrupt one is created or repaired under the lock.</summary>
    private TrustState Load()
    {
        var snapshot = Inspect();
        if (snapshot.Status is FileStatus.Valid)
        {
            return snapshot.State!;
        }

        if (snapshot.Status is FileStatus.Unreadable)
        {
            Log.Warning(snapshot.Error!, "Could not read the trusted macro script record {Path}; treating it as empty", FilePath);
            return TrustState.Distrusting();
        }

        try
        {
            using var updateLock = FileUpdateLock.Acquire(FilePath);
            return LoadLocked(out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not lock the trusted macro script record {Path}", FilePath);

            // Same as a failed write: a missing record keeps a creation time that is stable for this process
            // (so newer files are never trusted); a corrupt one trusts nothing.
            return snapshot.Status is FileStatus.Missing
                ? new TrustState(_unpersistedCreatedAt ??= _timeProvider.GetUtcNow(), [])
                : TrustState.Distrusting();
        }
    }

    /// <summary>Rereads the record with the update lock held, creating or repairing it when needed.</summary>
    /// <param name="canWrite">Whether the returned state may be written back (false for a record that could not be created or set aside).</param>
    private TrustState LoadLocked(out bool canWrite)
    {
        var snapshot = Inspect();
        switch (snapshot.Status)
        {
            case FileStatus.Valid:
                canWrite = true;
                return snapshot.State!;
            case FileStatus.Corrupt:
                return RecoverFromCorruptFile(snapshot.Error!, out canWrite);
            case FileStatus.Unreadable:
                Log.Warning(snapshot.Error!, "Could not read the trusted macro script record {Path}; treating it as empty", FilePath);
                canWrite = false;
                return TrustState.Distrusting();
            default:
                var created = new TrustState(_unpersistedCreatedAt ?? _timeProvider.GetUtcNow(), []);
                canWrite = TryWrite(created);

                // Keep the creation time stable for this process so a failing write never re-trusts newer files.
                _unpersistedCreatedAt = canWrite ? null : created.CreatedAt;
                return created;
        }
    }

    private Snapshot Inspect()
    {
        if (!File.Exists(FilePath))
        {
            return new Snapshot(FileStatus.Missing, State: null, Error: null);
        }

        try
        {
            if (new FileInfo(FilePath).Length > MaxFileBytes)
            {
                throw new InvalidDataException("Trusted macro script record is too large.");
            }

            var persisted = FileBackedJsonStorage.Read(FilePath, CrossMacroJsonContext.Default.PersistedTrustedMacroScripts);
            if (persisted is null || persisted.SchemaVersion != PersistedTrustedMacroScripts.CurrentSchemaVersion)
            {
                throw new InvalidDataException("Trusted macro script record is empty or has an unsupported version.");
            }

            var entries = persisted.Entries
                .Where(static entry => entry is not null && IsFingerprint(entry.Fingerprint))
                .ToList();
            var state = new TrustState(persisted.CreatedAt, entries);
            state.Trim(_maxEntries);
            return new Snapshot(FileStatus.Valid, state, Error: null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return new Snapshot(FileStatus.Corrupt, State: null, ex);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Replaced or set aside by another process between the existence check and the read.
            return new Snapshot(FileStatus.Missing, State: null, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Snapshot(FileStatus.Unreadable, State: null, ex);
        }
    }

    /// <summary>
    /// An unreadable record trusts nothing, and migration must not run again: a copy of the corrupt file is kept
    /// and the file is atomically replaced by an empty record that predates every file, so existing macros need a
    /// re-save instead of being silently trusted. When the replacement fails the corrupt file stays in place, so
    /// the next run is still fail-closed instead of starting a fresh record that would migrate everything.
    /// </summary>
    private TrustState RecoverFromCorruptFile(Exception ex, out bool canWrite)
    {
        Log.Warning(ex, "The trusted macro script record {Path} is corrupt; starting with an empty record", FilePath);
        var state = TrustState.Distrusting();
        try
        {
            var backupPath = FileBackedJsonStorage.CopyAsideCorruptFile(FilePath);
            canWrite = TryWrite(state);
            Log.Warning("Kept a copy of the corrupt trusted macro script record at {BackupPath}", backupPath);
        }
        catch (Exception copyException) when (copyException is IOException or UnauthorizedAccessException)
        {
            Log.Warning(copyException, "Could not set the corrupt trusted macro script record aside");
            canWrite = false;
        }

        return state;
    }

    private bool TryWrite(TrustState state)
    {
        try
        {
            var persisted = new PersistedTrustedMacroScripts
            {
                CreatedAt = state.CreatedAt,
                Entries = state.Entries,
            };
            FileBackedJsonStorage.Write(FilePath, persisted, CrossMacroJsonContext.Default.PersistedTrustedMacroScripts);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not write the trusted macro script record {Path}", FilePath);
            return false;
        }
    }

    private static bool IsFingerprint(string? value) =>
        value is { Length: FingerprintLength } && value.All(static c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private sealed class TrustState(DateTimeOffset createdAt, List<PersistedTrustedMacroScript> entries)
    {
        private HashSet<string>? _fingerprints;

        public DateTimeOffset CreatedAt { get; } = createdAt;

        public List<PersistedTrustedMacroScript> Entries { get; } = entries;

        /// <summary>A record that trusts nothing, not even files that predate it.</summary>
        public static TrustState Distrusting() => new(DateTimeOffset.UnixEpoch, []);

        public bool Contains(string fingerprint)
        {
            _fingerprints ??= new HashSet<string>(Entries.Select(static entry => entry.Fingerprint), StringComparer.Ordinal);
            return _fingerprints.Contains(fingerprint);
        }

        /// <summary>Drops the oldest entries beyond <paramref name="maxEntries"/>.</summary>
        public void Trim(int maxEntries)
        {
            if (Entries.Count > maxEntries)
            {
                Entries.RemoveRange(0, Entries.Count - maxEntries);
            }

            _fingerprints = null;
        }
    }
}
