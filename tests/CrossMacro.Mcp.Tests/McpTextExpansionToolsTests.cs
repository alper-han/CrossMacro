using CrossMacro.Cli.Commands;
using CrossMacro.Commands.Automation;
using CrossMacro.Core.Models.Automation.TextExpansion;
using CrossMacro.Mcp.Serialization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using NSubstitute;

namespace CrossMacro.Mcp.Tests;

public sealed class McpTextExpansionToolsTests
{
    [Fact]
    public async Task TextExpansionTools_ShouldMapStructuredResultsAndForwardAddOptions()
    {
        var service = new TestTextExpansionCommandService
        {
            ListResult = OperationResult.Ok(
                "1 text expansion(s).",
                new TextExpansionListData(
                [new TextExpansionData(
                    Trigger: ":mail",
                    Replacement: "me@example.com",
                    IsEnabled: true,
                    Method: "CtrlShiftV",
                    InsertionMode: "Paste",
                    DirectTypingMethod: "FastBatch")],
                "work",
                1)),
        };
        var tools = McpToolTestFactory.CreateTextExpansionTools(textExpansionCommandService: service);

        var list = await tools.ListTextExpansionsAsync("work", CancellationToken.None);
        var add = await tools.AddTextExpansionAsync(":sig", "Regards", "CtrlShiftV", "DirectTyping", "CompatibleKeyByKey", "work", cancellationToken: CancellationToken.None);

        Assert.True(list.Outcome.Success);
        Assert.Equal("work", list.ProfileId);
        Assert.Equal("me@example.com", Assert.Single(list.Expansions).Replacement);
        Assert.True(add.Outcome.Success);
        Assert.Equal(":sig", service.LastTrigger);
        Assert.Equal("Regards", service.LastReplacement);
        Assert.Equal(PasteMethod.CtrlShiftV, service.LastMethod);
        Assert.Equal(TextInsertionMode.DirectTyping, service.LastInsertionMode);
        Assert.Equal(DirectTypingMethod.CompatibleKeyByKey, service.LastDirectTypingMethod);
    }

    [Fact]
    public async Task TextExpansionMutation_ShouldRequireWriteCapability()
    {
        var policy = new McpCapabilityPolicy(new TestSettingsService(new AppSettings()));
        policy.SetRestricted(restricted: true);
        var tools = McpToolTestFactory.CreateTextExpansionTools(capabilityPolicy: policy);

        var result = await tools.RemoveTextExpansionAsync(":mail", cancellationToken: CancellationToken.None);

        Assert.False(result.Outcome.Success);
        Assert.Equal("capability_denied", Assert.Single(result.Outcome.Errors).Code);
    }

    [Fact]
    public async Task AddTextExpansion_ShouldRejectUndefinedNumericEnumValues()
    {
        var service = new TestTextExpansionCommandService();
        var tools = McpToolTestFactory.CreateTextExpansionTools(textExpansionCommandService: service);

        var result = await tools.AddTextExpansionAsync(":mail", "replacement", method: "999", cancellationToken: CancellationToken.None);

        Assert.False(result.Outcome.Success);
        Assert.Equal("invalid_arguments", Assert.Single(result.Outcome.Errors).Code);
        Assert.Null(service.LastTrigger);
    }

    [Fact]
    public async Task CommandAdd_ThenDedicatedEnable_AllowsAuthorizedMacro()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var add = await fixture.Bridge.ExecuteCommandAsync("text", ["add", ":job", "--macro", fixture.Allowed], token);
        Assert.False(add.IsError is true, JsonSerializer.Serialize(add));
        var stored = Assert.Single(fixture.Entries);
        Assert.Equal(fixture.Allowed, stored.MacroFilePath);
        stored.IsEnabled = false;
        var result = await fixture.Tools.EnableTextExpansionAsync(":job", cancellationToken: token);
        Assert.True(result.Outcome.Success);
        Assert.True(Assert.Single(fixture.Entries).IsEnabled);
    }

    [Fact]
    public async Task Protocol_AddMacroWithoutReplacement_PersistsAndReturnsTheAuthorizedPath()
    {
        using var fixture = new Fixture();
        await using var server = await InProcessMcpServer.StartAsync(builder =>
            builder.WithTools<McpTextExpansionTools>(fixture.Tools, McpJsonContext.Default.Options));
        var added = await server.Client.CallToolAsync("text_expansion.add", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["trigger"] = ":job",
            ["macroPath"] = fixture.Allowed,
        }, cancellationToken: server.Token);

        Assert.False(added.IsError is true, JsonSerializer.Serialize(added));
        var expansion = Assert.IsType<JsonElement>(added.StructuredContent).GetProperty("expansions")[0];
        Assert.Equal(fixture.Allowed, expansion.GetProperty("macroFilePath").GetString());
        Assert.Empty(expansion.GetProperty("replacement").GetString()!);
        var stored = Assert.Single(fixture.Entries);
        Assert.True(stored.IsEnabled);
        Assert.Equal(fixture.Allowed, stored.MacroFilePath);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("text", "allowed", null)]
    [InlineData(null, " ", null)]
    [InlineData(null, "job.macro", null)]
    [InlineData(null, "allowed", "CtrlV")]
    public async Task Add_RejectsAmbiguousMissingOrInvalidActions(string? replacement, string? macroPath, string? method)
    {
        using var root = new TempDirectory();
        if (macroPath is "allowed")
        {
            macroPath = root.WriteFile("job.macro");
        }

        var service = new TestTextExpansionCommandService();
        var tools = McpToolTestFactory.CreateTextExpansionTools(service);
        var result = await tools.AddTextExpansionAsync(":job", replacement, method, macroPath: macroPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("invalid_arguments", Assert.Single(result.Outcome.Errors).Code);
        Assert.Null(service.LastTrigger);
    }

    [Theory]
    [InlineData(null, false, true, "capability_denied")]
    [InlineData(null, true, false, "capability_denied")]
    [InlineData(null, true, true, "path_not_allowed")]
    [InlineData("text", false, true, "capability_denied")]
    [InlineData("text-expansion", true, false, "capability_denied")]
    [InlineData("text-expansion", true, true, "path_not_allowed")]
    public async Task AddAndEnable_RequireInputAutomationMacroReadAndAllowedPath(
        string? command, bool inputAutomation, bool macroRead, string error)
    {
        using var fixture = new Fixture(inputAutomation, macroRead);
        var token = TestContext.Current.CancellationToken;
        var path = inputAutomation && macroRead ? fixture.Denied : fixture.Allowed;
        if (command is null)
        {
            var add = await fixture.Tools.AddTextExpansionAsync(":job", macroPath: path, cancellationToken: token);
            Assert.Equal(error, Assert.Single(add.Outcome.Errors).Code);
        }
        else
        {
            var add = await fixture.Bridge.ExecuteCommandAsync(command, ["add", ":job", "--macro", path], token);
            AssertCommandDenied(add, error);
        }

        Assert.Empty(fixture.Entries);
        fixture.Entries.Add(new TextExpansionEntry(":job", string.Empty, isEnabled: false) { MacroFilePath = path });
        if (command is null)
        {
            var enable = await fixture.Tools.EnableTextExpansionAsync(":job", cancellationToken: token);
            Assert.Equal(error, Assert.Single(enable.Outcome.Errors).Code);
        }
        else
        {
            var enable = await fixture.Bridge.ExecuteCommandAsync(command, ["enable", ":job"], token);
            AssertCommandDenied(enable, error);
        }

        Assert.False(Assert.Single(fixture.Entries).IsEnabled);
        Assert.Equal(0, fixture.Saves);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReadAndDisable_NeverExposeUnauthorizedStoredMacroPaths(bool macroRead, bool allowedRoot)
    {
        using var fixture = new Fixture(inputAutomation: false, macroRead);
        var token = TestContext.Current.CancellationToken;
        var path = allowedRoot ? fixture.Allowed : fixture.Denied;
        fixture.Entries.Add(new TextExpansionEntry(":job", string.Empty) { MacroFilePath = path });
        var list = await fixture.Tools.ListTextExpansionsAsync(cancellationToken: token);
        var test = await fixture.Tools.TestTextExpansionAsync(":job", cancellationToken: token);
        var bridge = await fixture.Bridge.ExecuteCommandAsync("text", ["test", ":job"], token);
        var disable = await fixture.Tools.DisableTextExpansionAsync(":job", cancellationToken: token);

        Assert.True(test.Found);
        Assert.False(bridge.IsError is true);
        Assert.False(Assert.Single(fixture.Entries).IsEnabled);
        var expected = macroRead && allowedRoot ? path : string.Empty;
        foreach (var result in new[] { list, test, disable })
        {
            Assert.True(result.Outcome.Success);
            Assert.Equal(expected, Assert.Single(result.Expansions).MacroFilePath);
            Assert.DoesNotContain(Path.GetFileName(path), result.Outcome.Message, StringComparison.Ordinal);
        }

        if (expected.Length is 0)
        {
            Assert.DoesNotContain(Path.GetFileName(path), JsonSerializer.Serialize(bridge), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TextOnly_AddAndEnable_DoNotRequireMacroPermissions()
    {
        using var fixture = new Fixture(inputAutomation: false, macroRead: false);
        var token = TestContext.Current.CancellationToken;
        var add = await fixture.Tools.AddTextExpansionAsync(":job", "text", cancellationToken: token);
        Assert.True(add.Outcome.Success);
        var entry = Assert.Single(fixture.Entries);
        Assert.Null(entry.MacroFilePath);
        entry.IsEnabled = false;
        var enable = await fixture.Bridge.ExecuteCommandAsync("text-expansion", ["enable", ":job"], token);
        Assert.False(enable.IsError is true);
        Assert.True(Assert.Single(fixture.Entries).IsEnabled);
    }

    private static void AssertCommandDenied(CallToolResult result, string code)
    {
        Assert.True(result.IsError);
        var outcome = Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("outcome");
        Assert.Equal(code, outcome.GetProperty("errors")[0].GetProperty("code").GetString());
    }

    private sealed class Fixture : ITextExpansionStore, IDisposable
    {
        private readonly TempDirectory _root = new();
        private readonly TempDirectory _outside = new();
        private readonly AutomationTaskMutationGate _gate;
        public McpTextExpansionTools Tools { get; }
        public McpCommandTools Bridge { get; }
        public string Allowed { get; }
        public string Denied { get; }
        public List<TextExpansionEntry> Entries { get; private set; } = [];
        public int Saves { get; private set; }

        public Fixture(bool inputAutomation = true, bool macroRead = true)
        {
            Allowed = _root.WriteFile("job.macro");
            Denied = _outside.WriteFile("private.macro");
            var settings = new AppSettings();
            settings.McpSecurity.AllowCommandExecute = true;
            settings.McpSecurity.AllowTextExpansionRead = true;
            settings.McpSecurity.AllowTextExpansionWrite = true;
            settings.McpSecurity.AllowInputAutomation = inputAutomation;
            settings.McpSecurity.AllowMacroRead = macroRead;
            settings.McpSecurity.Paths = settings.McpSecurity.Paths.WithRoots(McpPathSetting.MacroRead, [_root.Path]);
            var service = new TestSettingsService(settings);
            var pathAuthorizer = new McpPathAuthorizer(new McpPathPolicy(service));
            var taskAuthorization = new AutomationTaskAuthorization();
            var authorization = new McpToolAuthorization(new McpCapabilityPolicy(service), pathAuthorizer,
                new TestScheduleCommands(), new TestShortcutCommands(), new TestTriggerCommands(), taskAuthorization);
            _gate = new AutomationTaskMutationGate(taskAuthorization);
            var manage = new ManageTextExpansion(this, McpToolTestFactory.CreateProfileManager(), Substitute.For<IProfileTextExpansionStore>(), _gate);
            var commands = new TextExpansionCommandService(manage);
            Tools = new McpTextExpansionTools(commands, authorization);
            var resolver = new TestCliCommandHandlerResolver(new TextExpansionCommandHandler(commands));
            Bridge = new McpCommandTools(McpToolTestFactory.CreateAutomation(), McpToolTestFactory.CreateOperationCoordinator(),
                McpToolTestFactory.CreateCommandLine(resolver), new TestProfileOperations(), authorization, pathAuthorizer);
        }

        public bool IsLoaded => true;
        public IList<TextExpansionEntry> GetCurrent() => Entries.ToList();
        public Task<IList<TextExpansionEntry>> LoadAsync() => Task.FromResult(GetCurrent());
        public Task SaveAsync(IEnumerable<TextExpansionEntry> expansions)
        {
            Entries = expansions.ToList();
            Saves++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _gate.Dispose();
            _root.Dispose();
            _outside.Dispose();
        }
    }
}
