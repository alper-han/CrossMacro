using CrossMacro.Core.Services.Scripting;

namespace CrossMacro.Mcp.Services.Security;

/// <summary>
/// Holds every script an MCP session runs to the session's capability and path policy. Admission checks
/// only see the request; a macro file, a step file or a stored task can still carry shell, clipboard or
/// screenshot steps, so the script runtime asks here right before each of those effects.
/// The same service graph serves plain CLI commands, which stay unrestricted until
/// <see cref="EnforceForSession"/> is called by the MCP server.
/// </summary>
public sealed class McpScriptEffectPolicy(IMcpCapabilityPolicy capabilityPolicy, McpPathAuthorizer pathAuthorizer) : IScriptEffectPolicy
{
    private readonly IMcpCapabilityPolicy _capabilityPolicy = capabilityPolicy;
    private readonly McpPathAuthorizer _pathAuthorizer = pathAuthorizer;
    private int _enforced;

    public void EnforceForSession() => Volatile.Write(ref _enforced, 1);

    public void DemandShell() => Demand(McpCapability.ShellExecute, "shell");

    public void DemandClipboardRead() => Demand(McpCapability.ClipboardRead, "clipboard read");

    public void DemandClipboardWrite() => Demand(McpCapability.ClipboardWrite, "clipboard write");

    public string DemandImageFileWrite(string path)
    {
        if (Volatile.Read(ref _enforced) is 0)
        {
            return path;
        }

        Demand(McpCapability.FileWrite, "screenshot output");
        if (!_pathAuthorizer.TryNormalizeScreenshotOutputPath(path, out var normalizedPath, out _) || normalizedPath is null)
        {
            throw new ScriptEffectDeniedException("MCP denied the script's screenshot output path.")
            {
                Reason = ScriptEffectDenialReason.PathNotAllowed,
            };
        }

        return normalizedPath;
    }

    private void Demand(McpCapability capability, string effect)
    {
        if (Volatile.Read(ref _enforced) is 0 || _capabilityPolicy.IsAllowed(capability))
        {
            return;
        }

        throw new ScriptEffectDeniedException(
            $"MCP denied the script's {effect} step: the {capability} capability is not enabled for this session.");
    }
}
