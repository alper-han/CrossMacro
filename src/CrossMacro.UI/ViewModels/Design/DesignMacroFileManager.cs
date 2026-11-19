
namespace CrossMacro.UI.ViewModels.Design;

internal sealed class DesignMacroFileManager : IMacroFileManager
{
    public Task<MacroSaveResult> SaveAsync(MacroSequence macro, string filePath) => Task.FromResult(default(MacroSaveResult));

    public Task<MacroSequence?> LoadAsync(string filePath) => Task.FromResult<MacroSequence?>(DesignPreviewSamples.CreateMacro("Loaded Nightly Export Retry"));
}
