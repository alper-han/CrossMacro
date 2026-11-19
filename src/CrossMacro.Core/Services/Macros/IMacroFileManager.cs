
namespace CrossMacro.Core.Services.Macros;

/// <summary>
/// Interface for macro file operations
/// </summary>
public interface IMacroFileManager
{
    /// <summary>
    /// Saves a macro sequence to a file. A thrown exception means the file was not written; a returned
    /// <see cref="MacroSaveResult"/> means it was, possibly without recording trust for the macro's shell steps.
    /// </summary>
    public Task<MacroSaveResult> SaveAsync(MacroSequence macro, string filePath);

    /// <summary>
    /// Loads a macro sequence from a file
    /// </summary>
    public Task<MacroSequence?> LoadAsync(string filePath);
}
