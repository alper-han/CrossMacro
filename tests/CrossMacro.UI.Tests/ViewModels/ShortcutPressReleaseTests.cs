namespace CrossMacro.UI.Tests.ViewModels;

public sealed class ShortcutPressReleaseTests
{
    [Fact]
    public void SelectingRelease_StopsHeldLoopAndRequiresBothFilesUntilPressIsCleared()
    {
        var editor = new ShortcutTaskEditor { MacroFilePath = "press.macro", LoopEnabled = true, RunWhileHeld = true };
        editor.AddHotkey("F9");
        editor.IsEnabled = true;
        Assert.True(editor.ToCore().RunWhileHeld);

        editor.RunOnRelease = true;
        Assert.False(editor.LoopEnabled);
        Assert.False(editor.RunWhileHeld);
        Assert.False(editor.IsEnabled);
        Assert.False(editor.CanBeEnabled);
        editor.ReleaseMacroFilePath = "release.macro";
        var pair = editor.ToCore();
        Assert.True(pair.RunOnPressAndRelease);
        Assert.Equal("press.macro", pair.MacroFilePath);
        Assert.Equal("release.macro", pair.ReleaseMacroFilePath);

        editor.RunOnPress = false;
        Assert.True(editor.CanBeEnabled);
        var release = editor.ToCore();
        Assert.True(release.RunOnRelease);
        Assert.False(release.RunOnPressAndRelease);
        Assert.Equal("release.macro", release.MacroFilePath);
        Assert.Empty(release.ReleaseMacroFilePath);
        editor.RunOnPress = true;
        editor.RunOnRelease = false;
        var press = editor.ToCore();
        Assert.Equal("press.macro", press.MacroFilePath);
        Assert.Empty(press.ReleaseMacroFilePath);
        Assert.False(press.UsesReleaseTrigger);
    }

    [Fact]
    public void SwitchingTheOnlyTrigger_MovesItsFileWithoutLosingTheEnabledState()
    {
        var editor = new ShortcutTaskEditor();
        editor.Load(new ShortcutTask
        {
            MacroFilePath = "single.macro",
            Hotkeys = { "F9" },
            RunWhileHeld = true,
            IsEnabled = true,
        });
        Assert.True(editor.LoopEnabled);
        Assert.True(editor.RunWhileHeld);
        Assert.True(editor.ToCore().RunWhileHeld);
        Assert.False(editor.ToCore().LoopEnabled);

        editor.RunOnPress = false;
        Assert.True(editor.RunOnRelease);
        Assert.False(editor.LoopEnabled);
        Assert.True(editor.IsEnabled);
        Assert.Equal("single.macro", editor.ReleaseMacroFilePath);
        Assert.Empty(editor.MacroFilePath);

        editor.RunOnRelease = false;
        Assert.True(editor.RunOnPress);
        Assert.True(editor.IsEnabled);
        Assert.Equal("single.macro", editor.MacroFilePath);
        Assert.Empty(editor.ReleaseMacroFilePath);
    }

    [Fact]
    public void ReleaseOnly_ReopeningAndAddingPressDoesNotReassignTheReleaseFile()
    {
        var editor = new ShortcutTaskEditor();
        editor.Load(new ShortcutTask { MacroFilePath = "single.macro", RunOnRelease = true, Hotkeys = { "F9" }, IsEnabled = true });
        Assert.False(editor.IsDirty);
        Assert.True(editor.IsEnabled);
        Assert.False(editor.RunOnPress);
        Assert.Equal("single.macro", editor.ReleaseMacroFilePath);

        editor.RunOnPress = true;
        Assert.False(editor.CanBeEnabled);
        editor.MacroFilePath = "new.macro";
        var pair = editor.ToCore();
        Assert.True(pair.RunOnPressAndRelease);
        Assert.Equal("new.macro", pair.MacroFilePath);
        Assert.Equal("single.macro", pair.ReleaseMacroFilePath);
    }

    [Fact]
    public async Task RunOnRelease_SavesAndReloadsOnlyThePrimaryMacro()
    {
        var macroPath = Path.GetTempFileName();
        try
        {
            var runtime = Substitute.For<IShortcutService>();
            var source = new ShortcutTask
            {
                MacroFilePath = "press.macro",
                ReleaseMacroFilePath = "previous-release.macro",
                RunOnPressAndRelease = true,
                Hotkeys = { "F9" },
            };
            runtime.Tasks.Returns(new ObservableCollection<ShortcutTask> { source });
            var dialogs = Substitute.For<IDialogService>();
            dialogs.ShowOpenFileDialogAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<FileDialogFilter>>()).Returns(macroPath);
            using var vm = Create(runtime, dialogs);
            await vm.InitializeAsync();

            vm.SelectedTask!.RunOnPress = false;
            await vm.BrowseReleaseMacroCommand.ExecuteAsync(parameter: null);
            vm.SelectedTask.IsEnabled = true;
            await vm.SaveCommand.ExecuteAsync(parameter: null);

            Assert.True(source.RunOnRelease);
            Assert.False(source.RunOnPressAndRelease);
            Assert.Equal(macroPath, source.MacroFilePath, StringComparer.Ordinal);
            Assert.Empty(source.ReleaseMacroFilePath);
            Assert.True(vm.SelectedTask.RunOnRelease);
            Assert.False(vm.SelectedTask.RunOnPress);
            Assert.Equal(macroPath, vm.SelectedReleaseMacroFilePath);
            Assert.True(vm.SelectedTask.IsEnabled);
            Assert.False(vm.SelectedTask.IsDirty);
        }
        finally
        {
            File.Delete(macroPath);
        }
    }

    [Fact]
    public async Task ReleasePicker_SameMacroCanBeSaved_AndUnsavedEditsSurviveRefresh()
    {
        var macroPath = Path.GetTempFileName();
        try
        {
            var runtime = Substitute.For<IShortcutService>();
            var source = new ShortcutTask { MacroFilePath = macroPath, Hotkeys = { "F9" } };
            runtime.Tasks.Returns(new ObservableCollection<ShortcutTask> { source });
            var dialogs = Substitute.For<IDialogService>();
            dialogs.ShowOpenFileDialogAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<FileDialogFilter>>()).Returns(macroPath);
            using var vm = Create(runtime, dialogs);
            await vm.InitializeAsync();
            vm.SelectedTask!.RunOnRelease = true;
            await vm.BrowseReleaseMacroCommand.ExecuteAsync(parameter: null);
            Assert.True(vm.SelectedTask.CanBeEnabled);
            await vm.SaveCommand.ExecuteAsync(parameter: null);
            Assert.True(source.RunOnPressAndRelease);
            Assert.Equal(macroPath, source.ReleaseMacroFilePath, StringComparer.Ordinal);
            Assert.False(vm.SelectedTask.IsDirty);
            vm.SelectedTask.ReleaseMacroFilePath = "unsaved.macro";
            vm.SelectedTask.RunOnRelease = false;
            await vm.RefreshEditorsAsync(propagateError: true);
            Assert.False(vm.SelectedTask.RunOnRelease);
            Assert.Equal("unsaved.macro", vm.SelectedTask.ReleaseMacroFilePath, StringComparer.Ordinal);
        }
        finally
        {
            File.Delete(macroPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasePicker_LateResultAfterTaskOrProfileSwitch_IsDiscarded(bool profileSwitch)
    {
        using var gate = new AutomationTaskMutationGate();
        var runtime = Substitute.For<IShortcutService>();
        var id = Guid.NewGuid();
        var tasks = new ObservableCollection<ShortcutTask> { new() { Id = id, MacroFilePath = "press.macro", ReleaseMacroFilePath = "original.macro", RunOnPressAndRelease = true, Hotkeys = { "F9" } } };
        runtime.Tasks.Returns(tasks);
        var dialogs = Substitute.For<IDialogService>();
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialogs.ShowOpenFileDialogAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<FileDialogFilter>>()).Returns(picker.Task);
        using var vm = Create(runtime, dialogs, gate);
        await vm.InitializeAsync();
        var original = vm.SelectedTask!;
        var browse = vm.BrowseReleaseMacroCommand.ExecuteAsync(parameter: null);
        if (profileSwitch)
        {
            await gate.RunAsync(() =>
            {
                _ = gate.AdvanceScopeGeneration();
                tasks.Clear();
                tasks.Add(new ShortcutTask { Id = id, MacroFilePath = "new-press.macro", ReleaseMacroFilePath = "new-release.macro", RunOnPressAndRelease = true, Hotkeys = { "F9" } });
                return Task.CompletedTask;
            }, CancellationToken.None);
            await vm.RefreshEditorsAsync(propagateError: true);
        }
        else
        {
            vm.SelectedTask = new ShortcutTaskEditor { ReleaseMacroFilePath = "new-release.macro" };
        }
        picker.SetResult("stale-choice.macro");
        await browse;
        Assert.Equal("original.macro", original.ReleaseMacroFilePath, StringComparer.Ordinal);
        Assert.Equal("new-release.macro", vm.SelectedTask!.ReleaseMacroFilePath, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ReleasePicker_Cancelled_KeepsPathAndFilename()
    {
        var runtime = Substitute.For<IShortcutService>();
        runtime.Tasks.Returns(new ObservableCollection<ShortcutTask>());
        var dialogs = Substitute.For<IDialogService>();
        dialogs.ShowOpenFileDialogAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<FileDialogFilter>>()).Returns(Task.FromResult<string?>(null));
        using var vm = Create(runtime, dialogs);
        vm.SelectedTask = new ShortcutTaskEditor { RunOnRelease = true, ReleaseMacroFilePath = "/tmp/release.macro" };
        await vm.BrowseReleaseMacroCommand.ExecuteAsync(parameter: null);
        Assert.Equal("/tmp/release.macro", vm.SelectedTask.ReleaseMacroFilePath, StringComparer.Ordinal);
        Assert.Equal("release.macro", vm.SelectedReleaseMacroFileName, StringComparer.Ordinal);
    }


    private static ShortcutViewModel Create(IShortcutService runtime, IDialogService dialogs, AutomationTaskMutationGate? gate = null)
    {
        var localization = Substitute.For<ILocalizationService>();
        localization.CurrentCulture.Returns(CultureInfo.GetCultureInfo("en"));
        localization[Arg.Any<string>()].Returns(call => call.Arg<string>());
        return new ShortcutViewModel(UiAutomationTestComposition.Create(runtime, gate), runtime, dialogs, Substitute.For<IGlobalHotkeyService>(), localization,
            new AcceptingShortcutHotkeyNormalizer(), uiDispatcher: ImmediateUiDispatcher.Instance);
    }
}
