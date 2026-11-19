using CrossMacro.Core.Services.Scripting;

namespace CrossMacro.Mcp.Tests;

public sealed class McpScriptEffectPolicyTests
{
    private static McpScriptEffectPolicy CreatePolicy(AppSettings settings, bool enforce = true)
    {
        var service = new TestSettingsService(settings);
        var policy = new McpScriptEffectPolicy(new McpCapabilityPolicy(service), new McpPathAuthorizer(new McpPathPolicy(service)));
        if (enforce)
        {
            policy.EnforceForSession();
        }

        return policy;
    }

    [Fact]
    public void BeforeAnMcpSessionStarts_EveryEffectIsAllowed()
    {
        var policy = CreatePolicy(new AppSettings(), enforce: false);

        Assert.Null(Record.Exception(policy.DemandShell));
        Assert.Null(Record.Exception(policy.DemandClipboardRead));
        Assert.Null(Record.Exception(policy.DemandClipboardWrite));
        Assert.Equal("relative/out.png", policy.DemandImageFileWrite("relative/out.png"));
    }

    [Fact]
    public void InAnMcpSession_DeniesShellByDefaultAndKeepsTheDefaultClipboardAllowance()
    {
        var policy = CreatePolicy(new AppSettings());

        _ = Assert.Throws<ScriptEffectDeniedException>(policy.DemandShell);
        _ = Assert.Throws<ScriptEffectDeniedException>(() => policy.DemandImageFileWrite(Path.Combine(Path.GetTempPath(), "out.png")));
        Assert.Null(Record.Exception(policy.DemandClipboardRead));
        Assert.Null(Record.Exception(policy.DemandClipboardWrite));
    }

    [Fact]
    public void InAnMcpSession_DeniesClipboardStepsWhenTheirCapabilitiesAreOff()
    {
        var settings = new AppSettings();
        settings.McpSecurity.AllowClipboardRead = false;
        settings.McpSecurity.AllowClipboardWrite = false;
        var policy = CreatePolicy(settings);

        _ = Assert.Throws<ScriptEffectDeniedException>(policy.DemandClipboardRead);
        _ = Assert.Throws<ScriptEffectDeniedException>(policy.DemandClipboardWrite);
    }

    [Fact]
    public void InAnMcpSession_AllowsEachEffectOnceItsCapabilityIsEnabled()
    {
        var settings = new AppSettings();
        settings.McpSecurity.AllowShellExecute = true;
        settings.McpSecurity.AllowClipboardRead = true;
        settings.McpSecurity.AllowClipboardWrite = true;
        var policy = CreatePolicy(settings);

        Assert.Null(Record.Exception(policy.DemandShell));
        Assert.Null(Record.Exception(policy.DemandClipboardRead));
        Assert.Null(Record.Exception(policy.DemandClipboardWrite));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void InAnMcpSession_DemandsOnlyTheEnabledCapability(bool shellEnabled, bool clipboardReadEnabled)
    {
        var settings = new AppSettings();
        settings.McpSecurity.AllowShellExecute = shellEnabled;
        settings.McpSecurity.AllowClipboardRead = clipboardReadEnabled;
        settings.McpSecurity.AllowClipboardWrite = false;
        var policy = CreatePolicy(settings);

        Assert.Equal(!shellEnabled, Throws(policy.DemandShell));
        Assert.Equal(!clipboardReadEnabled, Throws(policy.DemandClipboardRead));
        Assert.True(Throws(policy.DemandClipboardWrite));
    }

    [Fact]
    public void InAnMcpSession_DeniesScreenshotOutputWhenFileWriteIsOffEvenInsideTheRoot()
    {
        using var root = new TempDirectory();
        var settings = new AppSettings();
        settings.McpSecurity.Paths = settings.McpSecurity.Paths.WithRoots(McpPathSetting.ImageWrite, [root.Path]);
        var policy = CreatePolicy(settings);

        _ = Assert.Throws<ScriptEffectDeniedException>(() => policy.DemandImageFileWrite(Path.Combine(root.Path, "shot.png")));
    }

    [Fact]
    public void InAnMcpSession_DeniesScreenshotOutputOutsideTheConfiguredRoot()
    {
        using var root = new TempDirectory();
        using var outside = new TempDirectory();
        var settings = new AppSettings();
        settings.McpSecurity.AllowFileWrite = true;
        settings.McpSecurity.Paths = settings.McpSecurity.Paths.WithRoots(McpPathSetting.ImageWrite, [root.Path]);
        var policy = CreatePolicy(settings);

        _ = Assert.Throws<ScriptEffectDeniedException>(() => policy.DemandImageFileWrite(Path.Combine(outside.Path, "shot.png")));
        _ = Assert.Throws<ScriptEffectDeniedException>(() => policy.DemandImageFileWrite(Path.Combine(root.Path, "shot.txt")));
        _ = Assert.Throws<ScriptEffectDeniedException>(() => policy.DemandImageFileWrite("shot.png"));
    }

    [Fact]
    public void InAnMcpSession_ReturnsTheNormalizedPathForScreenshotOutputInsideTheRoot()
    {
        using var root = new TempDirectory();
        var settings = new AppSettings();
        settings.McpSecurity.AllowFileWrite = true;
        settings.McpSecurity.Paths = settings.McpSecurity.Paths.WithRoots(McpPathSetting.ImageWrite, [root.Path]);
        var policy = CreatePolicy(settings);
        var requested = Path.Combine(root.Path, "sub", "..", "shot.png");

        var normalized = policy.DemandImageFileWrite(requested);

        Assert.Equal(Path.GetFullPath(Path.Combine(root.Path, "shot.png")), normalized);
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ScriptEffectDeniedException)
        {
            return true;
        }
    }
}
