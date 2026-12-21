namespace CrossMacro.Platform.Linux.Tests.Services.Keyboard;

public sealed class XkbStateManagerTests
{
    [Theory]
    [InlineData(null, 'i')]
    [InlineData("", 'i')]
    [InlineData(" ", 'i')]
    [InlineData("\t", 'i')]
    [InlineData("us", 'i')]
    [InlineData("tr", 'ı')]
    [InlineData("us+dvorak", 'c')]
    public void Initialize_UsesUsForMissingLayout_AndPreservesDetectedLayout(string? layout, char expected)
    {
        Assert.SkipUnless(NativeLibrary.TryLoad("libxkbcommon.so.0", out var library), "The native XKB library is required.");
        NativeLibrary.Free(library);

        using var manager = new XkbStateManager();
        manager.Initialize(layout);

        Assert.Equal(expected, manager.GetCharFromKeyCode(InputEventCode.KEY_I, shift: false, altGr: false, capsLock: false));
    }

    [Fact]
    public void Initialize_WhenReplacementFails_PreservesPreviousMappingAndGeneration()
    {
        Assert.SkipUnless(NativeLibrary.TryLoad("libxkbcommon.so.0", out var library), "The native XKB library is required.");
        NativeLibrary.Free(library);

        using var manager = new XkbStateManager();
        manager.Initialize("tr");
        var generation = manager.Generation;
        manager.Initialize("nonexistentlayout");

        Assert.Equal('ı', manager.GetCharFromKeyCode(InputEventCode.KEY_I, shift: false, altGr: false, capsLock: false));
        Assert.Equal(generation, manager.Generation);
    }
}
