namespace CrossMacro.Platform.Linux.Tests.DisplayServer;


public sealed class IBusLayoutSourceTests
{
    [Fact]
    public void ParseEngineOutput_WhenEnglishXkbEngine_ReturnsLanguageCode()
    {
        var layout = IBusLayoutSource.ParseEngineOutput("xkb:us::eng");

        Assert.Equal("us", layout);
    }

    [Fact]
    public void ParseEngineOutput_WhenTurkishXkbEngine_ReturnsLanguageCode()
    {
        var layout = IBusLayoutSource.ParseEngineOutput("xkb:tr::tur\n");

        Assert.Equal("tr", layout);
    }

    [Fact]
    public void ParseEngineOutput_PreservesVariant_NotLanguageSuffix()
    {
        Assert.Equal("us+altgr-intl", IBusLayoutSource.ParseEngineOutput("xkb:us:altgr-intl:eng\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("simple")]
    [InlineData("xkb:")]
    [InlineData("xkb:us,fr::eng")]
    [InlineData("xkb:us:one+two:eng")]
    public void ParseEngineOutput_WhenOutputIsMissingOrMalformed_ReturnsNull(string? output)
    {
        Assert.Null(IBusLayoutSource.ParseEngineOutput(output));
    }
}
