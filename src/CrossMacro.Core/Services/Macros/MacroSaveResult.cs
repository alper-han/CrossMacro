namespace CrossMacro.Core.Services.Macros;

/// <summary>
/// What a macro save that wrote its file achieved beyond that. The default value is a plain success.
/// </summary>
/// <param name="ScriptTrustNotRecorded">
/// True when the file was written but this computer could not record that its shell steps are trusted:
/// the saved macro still counts as untrusted and playback keeps refusing its shell steps until a later save records it.
/// </param>
public readonly record struct MacroSaveResult(bool ScriptTrustNotRecorded);
