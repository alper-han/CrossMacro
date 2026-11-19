namespace CrossMacro.Infrastructure.Persistence.Macros;

/// <summary>One trusted script of <see cref="PersistedTrustedMacroScripts"/>.</summary>
internal sealed class PersistedTrustedMacroScript
{
    /// <summary>Lowercase hex SHA-256 of the normalized script steps.</summary>
    public string Fingerprint { get; init; } = string.Empty;

    public DateTimeOffset TrustedAt { get; init; }
}
