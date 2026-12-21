
namespace CrossMacro.Platform.Linux.Tests.Services.Keyboard;

public sealed class LinuxLayoutDetectorTests
{
    [Fact]
    public async Task TryResolveKdeLayout_ReturnsSelectedLayoutWithVariant()
    {
        var layout = await LinuxLayoutDetector.TryResolveKdeLayoutAsync(
            () => Task.FromResult<uint>(1),
            () => Task.FromResult<(string shortName, string variant, string displayName)[]>(
            [
                ("us", string.Empty, "English (US)"),
                ("de", "nodeadkeys", "German"),
            ]),
            CancellationToken.None);

        Assert.Equal("de+nodeadkeys", layout);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "us+altgr-intl")]
    [InlineData(2, "tr+f")]
    [InlineData(3, null)]
    public void TryParseGnomeLayout_UsesSourceTypeAndOriginalIndex(int index, string? expected)
    {
        const string sources = "[('ibus', 'mozc-jp'), ('xkb', 'US+altgr-intl'), ('ibus', 'xkb:tr:f:tur')]";

        Assert.Equal(expected, LinuxLayoutDetector.TryParseGnomeLayout(sources, index));
    }

    [Fact]
    public void TryParseHyprlandLayout_PrefersMainKeyboardAndMatchesEmptyVariantSlots()
    {
        const string devices = """
            {"keyboards": [
              {"layout":"us","active_layout_index":0,"main":false},
              {"layout":"us,tr","variant":",f","active_layout_index":1,"main":true}
            ]}
            """;

        Assert.Equal("tr+f", LinuxLayoutDetector.TryParseHyprlandLayout(devices));
    }

    [Fact]
    public void TryParseHyprlandLayout_UsesActiveKeymapWhenIndexIsUnavailable()
    {
        const string devices = """{"keyboards":[{"layout":"us,tr","variant":",f","active_keymap":"Turkish"}]}""";

        Assert.Equal("tr+f", LinuxLayoutDetector.TryParseHyprlandLayout(devices));
    }

    [Theory]
    [InlineData(0, "us")]
    [InlineData(1, "de+nodeadkeys")]
    [InlineData(2, "tr")]
    [InlineData(3, null)]
    public void TryParseX11Rules_MatchesActiveGroupAndVariant(int group, string? expected)
    {
        const string property = "evdev\0pc105\0us,de,tr\0,nodeadkeys,\0grp:alt_shift_toggle\0";

        Assert.Equal(expected, LinuxLayoutDetector.TryParseX11Rules(property, group));
    }

    [Theory]
    [InlineData("layout: us,fr\nvariant: ,oss", 1, "fr+oss")]
    [InlineData("layout: us,fr\nvariant: intl", 1, "fr")]
    [InlineData("   X11 Layout: us,fr\n  X11 Variant: intl,oss", 0, "us+intl")]
    [InlineData("   X11 Layout: (unset)", 0, null)]
    public void TryParseLayoutQuery_SelectsOneLayoutAndCorrespondingVariant(string output, int group, string? expected)
    {
        Assert.Equal(expected, LinuxLayoutDetector.TryParseLayoutQuery(output, group));
    }

    [Fact]
    public async Task TryResolveKdeLayout_ReturnsNull_ForOutOfRangeIndex()
    {
        var layout = await LinuxLayoutDetector.TryResolveKdeLayoutAsync(
            () => Task.FromResult<uint>(2),
            () => Task.FromResult<(string shortName, string variant, string displayName)[]>(
            [
                ("us", string.Empty, "English (US)"),
                ("de", "nodeadkeys", "German"),
            ]),
            CancellationToken.None);

        Assert.Null(layout);
    }

    [Fact]
    public async Task TryResolveKdeLayout_ReturnsNull_ForEmptyLayouts()
    {
        var layout = await LinuxLayoutDetector.TryResolveKdeLayoutAsync(
            () => Task.FromResult<uint>(0),
            () => Task.FromResult<(string shortName, string variant, string displayName)[]>([]),
            CancellationToken.None);

        Assert.Null(layout);
    }

    [Fact]
    public async Task TryResolveKdeLayout_ReturnsNull_WhenKdePathThrows()
    {
        var layout = await LinuxLayoutDetector.TryResolveKdeLayoutAsync(
            () => Task.FromException<uint>(new InvalidOperationException("KDE DBus unavailable")),
            () => Task.FromResult<(string shortName, string variant, string displayName)[]>(
            [
                ("us", string.Empty, "English (US)"),
            ]),
            CancellationToken.None);

        Assert.Null(layout);
    }

    [Fact]
    public async Task TryResolveKdeLayout_ObservesCancellationWhileAwaitingKdeResponse()
    {
        var response = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LinuxLayoutDetector.TryResolveKdeLayoutAsync(
                () => response.Task,
                () => Task.FromResult<(string shortName, string variant, string displayName)[]>([]),
                cancellation.Token));
    }
}
