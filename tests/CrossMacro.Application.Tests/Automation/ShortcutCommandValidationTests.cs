namespace CrossMacro.Application.Tests.Automation;

public sealed class ShortcutCommandValidationTests
{
    [Theory]
    [InlineData(true, false, false, null, null)]
    [InlineData(false, true, false, null, null)]
    [InlineData(false, false, true, null, null)]
    [InlineData(false, false, false, 2, null)]
    [InlineData(false, false, false, null, "release.macro")]
    public async Task AddAsync_RejectsConflictingOnReleaseOptions(bool pair, bool held, bool loop, int? repeat, string? releasePath)
    {
        var workflow = Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>();
        var commands = TaskCommandTestFactory.Shortcut(workflow);
        var result = await commands.ExecuteAsync(new ShortcutCommand(TaskCommandAction.Add,
            Name: "Release", MacroFilePath: "primary.macro", Hotkeys: ["F7"], RunOnRelease: true,
            RunOnPressAndRelease: pair, RunWhileHeld: held, Loop: loop, RepeatCount: repeat,
            ReleaseMacroFilePath: releasePath), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Invalid shortcut mode.", result.Message);
        await workflow.DidNotReceive().AddAsync(Arg.Any<ShortcutTask>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditAsync_RejectsRepeatDelayOnStoredOnReleaseTask()
    {
        var original = new ShortcutTask { RunOnRelease = true, MacroFilePath = "primary.macro", Hotkeys = { "F7" } };
        var workflow = Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>();
        workflow.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCollectionResult<ShortcutTask>([original], scopeGeneration: 0));
        var commands = TaskCommandTestFactory.Shortcut(workflow);

        var result = await commands.ExecuteAsync(new ShortcutCommand(TaskCommandAction.Edit,
            TaskId: original.Id.ToString(), RepeatDelayMs: 100), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Invalid shortcut mode.", result.Message);
        await workflow.DidNotReceive().UpdateAsync(Arg.Any<ShortcutTask>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AddAsync_RejectsIncompatiblePressReleaseModeBeforePersistence(bool held, bool loop)
    {
        var workflow = Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>();
        workflow.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCollectionResult<ShortcutTask>([], scopeGeneration: 0));
        var commands = TaskCommandTestFactory.Shortcut(workflow);
        var result = await commands.ExecuteAsync(new ShortcutCommand(TaskCommandAction.Add,
            Name: "Pair", MacroFilePath: "press.macro", Hotkeys: ["F7"],
            RunOnPressAndRelease: true, ReleaseMacroFilePath: "release.macro", RunWhileHeld: held, Loop: loop), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal("Invalid shortcut mode.", result.Message);
        await workflow.DidNotReceive().AddAsync(Arg.Any<ShortcutTask>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EditAsync_RejectsReleasePathWithoutPairModeAndLeavesOriginalUntouched()
    {
        var original = new ShortcutTask { Name = "Original", MacroFilePath = "press.macro", Hotkeys = { "F7" } };
        var workflow = Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>();
        workflow.ListAsync(Arg.Any<CancellationToken>()).Returns(new TaskCollectionResult<ShortcutTask>([original], scopeGeneration: 0));
        var commands = TaskCommandTestFactory.Shortcut(workflow);
        var result = await commands.ExecuteAsync(new ShortcutCommand(TaskCommandAction.Edit,
            TaskId: original.Id.ToString(), Name: "Changed", ReleaseMacroFilePath: "release.macro"), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal("Original", original.Name);
        Assert.Empty(original.ReleaseMacroFilePath);
        await workflow.DidNotReceive().UpdateAsync(Arg.Any<ShortcutTask>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddAsync_RejectsBlankHotkeyEntryInsteadOfSkippingIt()
    {
        var workflow = Substitute.For<IManageRunnableAutomationTasks<ShortcutTask>>();
        _ = workflow.ListAsync(Arg.Any<CancellationToken>())
            .Returns(new TaskCollectionResult<ShortcutTask>([], scopeGeneration: 0));
        var commands = TaskCommandTestFactory.Shortcut(workflow);

        var result = await commands.ExecuteAsync(
            new ShortcutCommand(
                TaskCommandAction.Add,
                Name: "Demo",
                MacroFilePath: "demo.macro",
                Hotkeys: ["Ctrl+A", " "]),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Invalid shortcut hotkeys.", result.Message);
        Assert.Equal("A shortcut chord is required.", Assert.Single(result.Errors));
        await workflow.DidNotReceive().AddAsync(
            Arg.Any<ShortcutTask>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }
}
