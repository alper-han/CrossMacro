namespace CrossMacro.Infrastructure.Persistence.Macros;

/// <summary>
/// Infrastructure-owned representation of trusted-macro-scripts.json in the application config directory.
/// </summary>
internal sealed class PersistedTrustedMacroScripts
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>When this record was first created. Macro files not newer than this were already on disk before it existed.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Trusted script fingerprints, oldest first.</summary>
    public List<PersistedTrustedMacroScript> Entries { get; init; } = [];
}