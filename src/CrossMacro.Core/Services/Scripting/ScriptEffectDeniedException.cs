namespace CrossMacro.Core.Services.Scripting;

/// <summary>A script step was refused by the host's <see cref="IScriptEffectPolicy"/>.</summary>
public sealed class ScriptEffectDeniedException : InvalidOperationException
{
    public ScriptEffectDenialReason Reason { get; init; }

    public ScriptEffectDeniedException()
    {
    }

    public ScriptEffectDeniedException(string message)
        : base(message)
    {
    }

    public ScriptEffectDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
