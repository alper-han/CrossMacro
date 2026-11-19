namespace CrossMacro.Core.Services.Scripting;

/// <summary>
/// Decides whether a running script may reach outside input simulation. The script runtime asks
/// immediately before each effect, so the answer holds for macro files, inline steps, step files and
/// stored tasks alike. A denial throws <see cref="ScriptEffectDeniedException"/>.
/// </summary>
public interface IScriptEffectPolicy
{
    public void DemandShell();

    public void DemandClipboardRead();

    public void DemandClipboardWrite();

    /// <returns>The path the script may write, which can be a normalized form of <paramref name="path"/>.</returns>
    public string DemandImageFileWrite(string path);
}
