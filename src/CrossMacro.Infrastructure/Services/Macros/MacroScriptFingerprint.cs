using System.Buffers.Binary;
using System.Security.Cryptography;

namespace CrossMacro.Infrastructure.Services.Macros;

/// <summary>
/// Content fingerprint of a macro's script steps. Events, name and other metadata are deliberately excluded:
/// only the script can run commands, so only a script change should invalidate trust.
/// </summary>
/// <remarks>
/// The normalization mirrors what a save and reload does to the steps (blank steps and <c>#</c> comment steps
/// are not persisted, line endings are unified, trailing whitespace is not significant), so the fingerprint of
/// the saved macro equals that of the macro read back from the file. Every step is length-prefixed, so a
/// two-step script can never collide with a single multi-line step.
/// </remarks>
internal static class MacroScriptFingerprint
{
    public static string Compute(IEnumerable<string> scriptSteps)
    {
        ArgumentNullException.ThrowIfNull(scriptSteps);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var step in scriptSteps)
        {
            if (string.IsNullOrWhiteSpace(step) || step.AsSpan().TrimStart().StartsWith('#'))
            {
                continue;
            }

            var normalized = step.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd();
            var bytes = Encoding.UTF8.GetBytes(normalized);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
