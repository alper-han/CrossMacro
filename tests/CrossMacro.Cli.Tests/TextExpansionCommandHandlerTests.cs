using CrossMacro.Commands.Automation;
using CrossMacro.Core.Models.Automation.TextExpansion;

namespace CrossMacro.Cli.Tests;

public sealed class TextExpansionCommandHandlerTests
{
    [Fact]
    public async Task ExecuteAsync_List_DelegatesProfileAndCancellation()
    {
        var service = Substitute.For<ITextExpansionCommandService>();
        _ = service.ListAsync("work", Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok("Loaded expansions."));
        var handler = new TextExpansionCommandHandler(service);
        using var cancellationSource = new CancellationTokenSource();
        var cancellationToken = cancellationSource.Token;

        var result = await handler.ExecuteAsync(
            new TextExpansionOptions(TextExpansionAction.List, ProfileIdentifier: "work"),
            cancellationToken);

        Assert.True(result.Success);
        _ = await service.Received(1).ListAsync("work", cancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Add_DelegatesAllOptions()
    {
        var service = Substitute.For<ITextExpansionCommandService>();
        _ = service.AddAsync(
                "brb",
                "be right back",
                PasteMethod.CtrlShiftV,
                TextInsertionMode.DirectTyping,
                DirectTypingMethod.CompatibleKeyByKey,
                "work",
                Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok("Expansion added."));
        var handler = new TextExpansionCommandHandler(service);
        var options = new TextExpansionOptions(
            TextExpansionAction.Add,
            Trigger: "brb",
            Replacement: "be right back",
            Method: PasteMethod.CtrlShiftV,
            InsertionMode: TextInsertionMode.DirectTyping,
            DirectTypingMethod: DirectTypingMethod.CompatibleKeyByKey,
            ProfileIdentifier: "work");

        var result = await handler.ExecuteAsync(options, CancellationToken.None);

        Assert.True(result.Success);
        _ = await service.Received(1).AddAsync(
            "brb",
            "be right back",
            PasteMethod.CtrlShiftV,
            TextInsertionMode.DirectTyping,
            DirectTypingMethod.CompatibleKeyByKey,
            "work",
            CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_AddMacro_StoresAnAbsolutePathInsteadOfReplacementText()
    {
        using var files = new TempDirectory();
        var path = files.WriteFile("run job.macro");
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, path);
        var parsed = CliCommandRouter.Parse(["text", "add", ":job", "--macro", relative, "--profile", "work", "--json"]);
        var options = Assert.IsType<TextExpansionOptions>(parsed.Options);
        Assert.True(options.JsonOutput);
        Assert.Null(options.Replacement);
        var manage = Substitute.For<IManageTextExpansion>();
        var handler = new TextExpansionCommandHandler(new TextExpansionCommandService(manage));

        var result = await handler.ExecuteAsync(options, TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        var added = Assert.IsType<TextExpansionData>(result.Data);
        Assert.Equal(path, added.MacroFilePath);
        Assert.Empty(added.Replacement);
        _ = await manage.Received().AddAsync(
            Arg.Is<TextExpansionEntry>(entry => entry.Trigger == ":job" && entry.MacroFilePath == path && entry.IsEnabled),
            "work", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownAction_ReturnsInvalidArgumentsWithoutCallingService()
    {
        var service = Substitute.For<ITextExpansionCommandService>();
        var handler = new TextExpansionCommandHandler(service);
        var cancellationToken = TestContext.Current.CancellationToken;

        var result = await handler.ExecuteAsync(
            new TextExpansionOptions((TextExpansionAction)999),
            cancellationToken);

        Assert.False(result.Success);
        Assert.Equal(ExecutionOutcomeCode.InvalidArguments, result.Outcome);
        _ = service.DidNotReceiveWithAnyArgs().ListAsync(default, cancellationToken);
    }
}
