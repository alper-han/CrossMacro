namespace CrossMacro.Cli.Tests;

public sealed class SettingsProfileParsingTests
{
    [Fact]
    public void Parse_WhenSettingsGetWithKey_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "get", "playback.speed", "--json"]);

        Assert.False(result.ShouldStartGui);
        Assert.True(result.IsSuccess);
        var options = Assert.IsType<SettingsGetOptions>(result.Options);
        Assert.Equal("playback.speed", options.Key);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenSettingsSet_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "set", "playback.loop", "true", "--json"]);

        Assert.False(result.ShouldStartGui);
        Assert.True(result.IsSuccess);
        var options = Assert.IsType<SettingsSetOptions>(result.Options);
        Assert.Equal("playback.loop", options.Key);
        Assert.Equal("true", options.Value);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenSettingsSetWithNegativeNumericValue_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "set", "playback.speed", "-0.5", "--json"]);

        Assert.False(result.ShouldStartGui);
        Assert.True(result.IsSuccess);
        var options = Assert.IsType<SettingsSetOptions>(result.Options);
        Assert.Equal("playback.speed", options.Key);
        Assert.Equal("-0.5", options.Value);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenSettingsSetMissingValueAndJsonProvided_ReturnsUsageError()
    {
        var result = CliCommandRouter.Parse(["settings", "set", "logging.level", "--json"]);

        Assert.False(result.IsSuccess);
        Assert.Equal("settings set requires <key> and <value>.", result.ErrorMessage);
        Assert.Equal(["Usage: crossmacro settings set <key> <value> [--json] [--log-level <level>]"], result.ErrorDetails);
    }

    [Fact]
    public void Parse_WhenSettingsGetAll_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "get", "--all", "--json"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<SettingsGetOptions>(result.Options);
        Assert.True(options.All);
        Assert.Null(options.Key);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenSettingsListKeys_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "list-keys", "--json"]);

        Assert.True(result.IsSuccess);
        _ = Assert.IsType<SettingsListKeysOptions>(result.Options);
    }

    [Fact]
    public void Parse_WhenSettingsReset_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["settings", "reset", "ui.theme", "--json"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<SettingsResetOptions>(result.Options);
        Assert.Equal("ui.theme", options.Key);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenProfileDeleteWithForce_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["profile", "delete", "work", "--force", "--json"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ProfileOptions>(result.Options);
        Assert.Equal(ProfileAction.Delete, options.Action);
        Assert.Equal("work", options.ProfileIdentifier);
        Assert.True(options.Force);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenProfileRename_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["profile", "rename", "work", "office"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ProfileOptions>(result.Options);
        Assert.Equal(ProfileAction.Rename, options.Action);
        Assert.Equal("work", options.ProfileIdentifier);
        Assert.Equal("office", options.NewName);
    }

    [Fact]
    public void Parse_WhenTextExpansionAddWithOptions_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse([
            "text-expansion",
            "add",
            ":mail",
            "me@example.com",
            "--method",
            "CtrlShiftV",
            "--insertion-mode",
            "DirectTyping",
            "--direct-typing-method",
            "CompatibleKeyByKey",
            "--profile",
            "work",
            "--json",
        ]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<TextExpansionOptions>(result.Options);
        Assert.Equal(TextExpansionAction.Add, options.Action);
        Assert.Equal(":mail", options.Trigger);
        Assert.Equal("me@example.com", options.Replacement);
        Assert.Equal(CrossMacro.Core.Models.Automation.TextExpansion.PasteMethod.CtrlShiftV, options.Method);
        Assert.Equal(CrossMacro.Core.Models.Automation.TextExpansion.TextInsertionMode.DirectTyping, options.InsertionMode);
        Assert.Equal(CrossMacro.Core.Models.Automation.TextExpansion.DirectTypingMethod.CompatibleKeyByKey, options.DirectTypingMethod);
        Assert.Equal("work", options.ProfileIdentifier);
        Assert.True(options.JsonOutput);
    }

    [Theory]
    [InlineData("--macro")]
    [InlineData("--macro", " ")]
    [InlineData("--macro", "first.macro", "--macro", "second.macro")]
    [InlineData("replacement", "--macro", "job.macro")]
    [InlineData("--macro", "job.macro", "")]
    [InlineData("--method", "CtrlV", "--macro", "job.macro")]
    [InlineData("--macro", "job.macro", "--insertion-mode", "Paste")]
    [InlineData("--macro", "job.macro", "--direct-typing-method", "FastBatch")]
    public void Parse_TextExpansionRejectsMissingOrConflictingMacroArguments(params string[] arguments)
    {
        var result = CliCommandRouter.Parse(["text-expansion", "add", ":job", .. arguments, "--json"]);

        Assert.False(result.IsSuccess);
        Assert.True(result.PrefersJsonOutput);
    }

    [Fact]
    public void Parse_TextExpansionRejectsMacroOutsideAdd()
    {
        var result = CliCommandRouter.Parse(["text", "test", ":job", "--macro", "job.macro"]);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Parse_WhenSettingsGetHelp_ReturnsHelpWithTopic()
    {
        var result = CliCommandRouter.Parse(["settings", "get", "--help"]);

        Assert.True(result.ShowHelp);
        Assert.Equal("settings.get", result.HelpTopic);
    }

    [Fact]
    public void Parse_WhenSettingsRootHelp_ReturnsHelpWithTopic()
    {
        var result = CliCommandRouter.Parse(["settings", "--help"]);

        Assert.True(result.ShowHelp);
        Assert.Equal("settings", result.HelpTopic);
    }

    [Fact]
    public void Parse_WhenSettingsSetHelp_ReturnsHelpWithTopic()
    {
        var result = CliCommandRouter.Parse(["settings", "set", "--help"]);

        Assert.True(result.ShowHelp);
        Assert.Equal("settings.set", result.HelpTopic);
    }

    [Fact]
    public void Parse_WhenClipboardGetWithJson_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["clipboard", "get", "--json", "--log-level", "debug"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ClipboardOptions>(result.Options);
        Assert.Equal(ClipboardAction.Get, options.Action);
        Assert.True(options.JsonOutput);
        Assert.Equal("Debug", options.LogLevel);
    }

    [Fact]
    public void Parse_WhenClipboardSetFile_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["clipboard", "set", "--file", "/tmp/message.txt", "--json"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ClipboardOptions>(result.Options);
        Assert.Equal(ClipboardAction.Set, options.Action);
        Assert.Equal("/tmp/message.txt", options.FilePath);
        Assert.True(options.JsonOutput);
    }

    [Fact]
    public void Parse_WhenClipboardSetText_PreservesTextAndLeavesFileUnset()
    {
        var result = CliCommandRouter.Parse(["clipboard", "set", "hello", "--log-level", "warning"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ClipboardOptions>(result.Options);
        Assert.Equal(ClipboardAction.Set, options.Action);
        Assert.Equal("hello", options.Text);
        Assert.Null(options.FilePath);
        Assert.False(options.JsonOutput);
        Assert.Equal("Warning", options.LogLevel);
    }

    [Fact]
    public void Parse_WhenClipboardClearWithJson_ReturnsOptions()
    {
        var result = CliCommandRouter.Parse(["clipboard", "clear", "--json", "--log-level", "debug"]);

        Assert.True(result.IsSuccess);
        var options = Assert.IsType<ClipboardOptions>(result.Options);
        Assert.Equal(ClipboardAction.Clear, options.Action);
        Assert.True(options.JsonOutput);
        Assert.Equal("Debug", options.LogLevel);
    }

    [Fact]
    public void Parse_WhenClipboardClearHasOperand_ReturnsError()
    {
        var result = CliCommandRouter.Parse(["clipboard", "clear", "extra"]);

        Assert.False(result.IsSuccess);
        Assert.Contains("clipboard clear", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_WhenClipboardSetHasTextAndFile_ReturnsError()
    {
        var result = CliCommandRouter.Parse(["clipboard", "set", "hello", "--file", "/tmp/message.txt"]);

        Assert.False(result.IsSuccess);
        Assert.Contains("either <text> or --file", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_WhenClipboardSetHasNoSource_PreservesJsonErrorPreference()
    {
        var result = CliCommandRouter.Parse(["clipboard", "set", "--json"]);

        Assert.False(result.IsSuccess);
        Assert.Contains("clipboard set requires", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(result.PrefersJsonOutput);
    }
}
