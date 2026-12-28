
namespace CrossMacro.UI.Services.Playback;

internal static class PlaybackExecutionPlanner
{
    public static PlaybackExecutionPlan CreatePlan(LoadedMacroSession loadedMacroSession)
    {
        ArgumentNullException.ThrowIfNull(loadedMacroSession);

        var mode = GetEffectivePlaybackMode(loadedMacroSession);
        if (mode is not LoadedMacroPlaybackMode.SequentialCycle)
        {
            return CreateSingleMacroPlan(mode, loadedMacroSession.SelectedMacro);
        }

        var sequenceSnapshot = loadedMacroSession.CreateSequentialCycleSnapshot();
        if (sequenceSnapshot.Count is 0)
        {
            return CreateSingleMacroPlan(LoadedMacroPlaybackMode.SelectedOnly, loadedMacroSession.SelectedMacro);
        }

        var macroWithoutEventsName = FindMacroName(sequenceSnapshot, static macro => !HasPlayableEvents(macro));
        if (macroWithoutEventsName is not null)
        {
            return new PlaybackExecutionPlan(mode, ActiveMacro: null, sequenceSnapshot, macroWithoutEventsName);
        }

        // Checked for the whole list before anything plays, so an untrusted macro later on never lets the
        // trusted ones before it run first. PlaybackValidator applies the same MacroSequence rule per macro.
        var untrustedShellMacroName = FindMacroName(sequenceSnapshot, static macro => macro.HasUntrustedShellScript);
        if (untrustedShellMacroName is not null)
        {
            return new PlaybackExecutionPlan(mode, ActiveMacro: null, sequenceSnapshot, MacroWithoutEventsName: null, untrustedShellMacroName);
        }

        return new PlaybackExecutionPlan(mode, sequenceSnapshot[0].Macro, sequenceSnapshot, MacroWithoutEventsName: null);
    }

    public static MacroSequence? GetPreviewMacro(LoadedMacroSession loadedMacroSession) =>
        GetPreviewItem(loadedMacroSession)?.Macro;

    /// <summary>The list item playback starts with: the selection, or the first loaded macro in a sequential cycle.</summary>
    public static LoadedMacroListItem? GetPreviewItem(LoadedMacroSession loadedMacroSession)
    {
        ArgumentNullException.ThrowIfNull(loadedMacroSession);

        return loadedMacroSession.SelectedMacroItem
            ?? (GetEffectivePlaybackMode(loadedMacroSession) is LoadedMacroPlaybackMode.SequentialCycle
                ? loadedMacroSession.LoadedMacros[0]
                : null);
    }

    public static bool HasPlayableEvents(MacroSequence? macro)
    {
        return MacroPlayableActionCounter.HasPlayableActions(macro);
    }

    private static PlaybackExecutionPlan CreateSingleMacroPlan(LoadedMacroPlaybackMode mode, MacroSequence? activeMacro)
    {
        return new PlaybackExecutionPlan(mode, activeMacro, [], MacroWithoutEventsName: null);
    }

    private static LoadedMacroPlaybackMode GetEffectivePlaybackMode(LoadedMacroSession loadedMacroSession)
    {
        return loadedMacroSession.Count is 0
            ? LoadedMacroPlaybackMode.SelectedOnly
            : loadedMacroSession.PlaybackMode;
    }

    private static string? FindMacroName(IReadOnlyList<LoadedMacroListItem> sequenceSnapshot, Func<MacroSequence, bool> matches)
    {
        var item = sequenceSnapshot.FirstOrDefault(candidate => matches(candidate.Macro));
        if (item is null)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(item.Name) ? MacroNameDefaults.UnnamedMacroName : item.Name;
    }
}
