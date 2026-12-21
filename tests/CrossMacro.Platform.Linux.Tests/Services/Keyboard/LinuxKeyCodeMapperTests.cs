namespace CrossMacro.Platform.Linux.Tests.Services.Keyboard;

public sealed class LinuxKeyCodeMapperTests
{
    [Fact]
    public void GetKeyCode_WhenNameComesFromTheKeymap_ScansTheKeymapOnlyOnce()
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[20 + X11InputCodes.KeycodeOffset] = "z";
        xkb.Names[21 + X11InputCodes.KeycodeOffset] = "y";
        var mapper = new LinuxKeyCodeMapper(xkb);

        Assert.Equal(20, mapper.GetKeyCode("Z"));
        var callsAfterFirstLookup = xkb.Utf8Calls;
        Assert.Equal("Z", mapper.GetKeyName(20));
        Assert.Equal("Y", mapper.GetKeyName(21));
        Assert.Equal(21, mapper.GetKeyCode("y"));
        Assert.Equal(20, mapper.GetKeyCode("z"));
        Assert.Equal(-1, mapper.GetKeyCode("NoSuchKey"));

        Assert.True(callsAfterFirstLookup > 0);
        Assert.Equal(callsAfterFirstLookup, xkb.Utf8Calls);
    }

    [Fact]
    public void GetKeyCode_WhenKeymapIsReplaced_ReflectsTheNewLayout()
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[20 + X11InputCodes.KeycodeOffset] = "ö";
        var mapper = new LinuxKeyCodeMapper(xkb);
        Assert.Equal(20, mapper.GetKeyCode("Ö"));

        xkb.Names.Clear();
        xkb.Names[30 + X11InputCodes.KeycodeOffset] = "ö";
        xkb.Generation++;

        Assert.Equal(30, mapper.GetKeyCode("ö"));
    }

    [Fact]
    public void GetKeyCode_WhenXkbBecomesInitializedAfterAnEarlierLookup_UsesTheKeymapNames()
    {
        var xkb = new FakeXkbStateManager { Initialized = false };
        xkb.Names[20 + X11InputCodes.KeycodeOffset] = "ö";
        var mapper = new LinuxKeyCodeMapper(xkb);
        Assert.Equal(-1, mapper.GetKeyCode("Ö"));
        Assert.Equal("T", mapper.GetKeyName(20));

        xkb.Initialized = true;

        Assert.Equal(20, mapper.GetKeyCode("Ö"));
        Assert.Equal("Ö", mapper.GetKeyName(20));
    }

    [Fact]
    public void GetKeyCode_WhenSeveralKeysShareAName_ReturnsTheLowestKeyCode()
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[40 + X11InputCodes.KeycodeOffset] = "ß";
        xkb.Names[35 + X11InputCodes.KeycodeOffset] = "ß";
        var mapper = new LinuxKeyCodeMapper(xkb);

        Assert.Equal(35, mapper.GetKeyCode("ß"));
        Assert.Equal("ß", mapper.GetKeyName(35));
        Assert.Equal("Key40", mapper.GetKeyName(40));
        Assert.Equal(40, mapper.GetKeyCode("Key40"));
    }

    [Fact]
    public void GetKeyName_WhenCollisionDisappears_RefreshesBothDirectionsAndKeepsSavedPhysicalName()
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[35 + X11InputCodes.KeycodeOffset] = "ö";
        xkb.Names[40 + X11InputCodes.KeycodeOffset] = "Ö";
        var mapper = new LinuxKeyCodeMapper(xkb);

        var savedName = mapper.GetKeyName(40);
        Assert.Equal("Key40", savedName);
        Assert.Equal(35, mapper.GetKeyCode("ö"));

        xkb.Names[35 + X11InputCodes.KeycodeOffset] = "ç";
        xkb.Generation++;

        Assert.Equal("Ö", mapper.GetKeyName(40));
        Assert.Equal("Ç", mapper.GetKeyName(35));
        Assert.Equal(40, mapper.GetKeyCode("ö"));
        Assert.Equal(40, mapper.GetKeyCode(savedName));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\u0001")]
    [InlineData("\u200B")]
    [InlineData("a+b")]
    [InlineData("Ctrl")]
    [InlineData("Key35")]
    public void GetKeyName_WhenLayoutLabelCannotIdentifyAKey_UsesThePhysicalCode(string label)
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[30 + X11InputCodes.KeycodeOffset] = label;
        var mapper = new LinuxKeyCodeMapper(xkb);

        Assert.Equal("Key30", mapper.GetKeyName(30));
        Assert.Equal(30, mapper.GetKeyCode("Key30"));
        Assert.Equal(29, mapper.GetKeyCode("Ctrl"));
        Assert.Equal(35, mapper.GetKeyCode("Key35"));
    }

    [Theory]
    [InlineData("ğ", "Ğ")]
    [InlineData("中", "中")]
    [InlineData("\U00020000", "\U00020000")]
    [InlineData("+", "+")]
    public void GetKeyName_WhenLayoutCharacterIsUnique_KeepsPrintableLabel(string label, string expected)
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[40 + X11InputCodes.KeycodeOffset] = label;
        var mapper = new LinuxKeyCodeMapper(xkb);

        Assert.Equal(expected, mapper.GetKeyName(40));
        Assert.Equal(40, mapper.GetKeyCode(label));
        Assert.Equal(40, mapper.GetKeyCode(expected));
    }

    [Theory]
    [InlineData(97, "Ctrl", "RCtrl")]
    [InlineData(54, "Shift", "RShift")]
    [InlineData(126, "Super", "RSuper")]
    [InlineData(100, "AltGr", "RAlt")]
    [InlineData(28, "Enter", "Return")]
    [InlineData(78, "Numpad+", "Numpad+")]
    [InlineData(194, "F24", "f24")]
    public void GetKeyName_WhenKeyHasASemanticName_PreservesDisplayAndExistingAliases(
        int code, string displayName, string alias)
    {
        var xkb = new FakeXkbStateManager { Initialized = true };
        xkb.Names[(uint)code + X11InputCodes.KeycodeOffset] = "ö";
        var mapper = new LinuxKeyCodeMapper(xkb);

        Assert.Equal(displayName, mapper.GetKeyName(code));
        Assert.Equal(code, mapper.GetKeyCode(alias));
        Assert.Equal(-1, mapper.GetKeyCode("ö"));
    }

    private sealed class FakeXkbStateManager : IXkbStateManager
    {
        public bool Initialized { get; set; }

        public int Generation { get; set; }

        public int Utf8Calls { get; private set; }

        public Dictionary<uint, string> Names { get; } = [];

        public bool IsInitialized => Initialized;

        public void Initialize(string? layout) { /* Layout is driven through Generation. */ }

        public string? GetUtf8String(uint keycode)
        {
            Utf8Calls++;
            return Names.GetValueOrDefault(keycode);
        }

        public char? GetCharFromKeyCode(int keyCode, bool shift, bool altGr, bool capsLock) => null;

        public (int KeyCode, bool Shift, bool AltGr)? GetInputForChar(char c) => null;

        public void Dispose() { /* Nothing to release. */ }
    }
}
