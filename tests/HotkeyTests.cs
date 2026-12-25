using System.Windows.Forms;
using Xunit;

public class HotkeyTests
{
    [Theory]
    [InlineData("Alt+Q")]
    [InlineData("Win+Ctrl+Alt+Shift+Z")]
    [InlineData("Ctrl+1")]
    [InlineData("F8")]
    [InlineData("Alt+PageDown")]
    [InlineData("Ctrl+Num+")]
    [InlineData("Ctrl+Num-")]
    [InlineData("Ctrl+Oemplus")]
    [InlineData("Mouse4")]
    [InlineData("Ctrl+MiddleClick")]
    [InlineData("")]
    public void TextSurvivesARoundTrip(string text)
    {
        Hotkey hotkey;
        Assert.True(Hotkey.TryParse(text, out hotkey));
        Assert.Equal(text, hotkey.ToString());
    }

    [Fact]
    public void ParsingIgnoresCaseSpacesAndModifierOrder()
    {
        Hotkey hotkey;
        Assert.True(Hotkey.TryParse(" shift + CTRL + z ", out hotkey));
        Assert.Equal(new Hotkey(Modifiers.Ctrl | Modifiers.Shift, Keys.Z), hotkey);
    }

    [Theory]
    [InlineData("Alt+")]
    [InlineData("Alt+Banana")]
    [InlineData("Hyper+Q")]
    [InlineData("Alt+123")]
    [InlineData("Ctrl")]
    [InlineData("Alt+ControlKey")]
    [InlineData("A,B")]
    public void NonsenseIsRejected(string text)
    {
        Hotkey hotkey;
        Assert.False(Hotkey.TryParse(text, out hotkey));
        Assert.False(hotkey.IsSet);
    }

    [Theory]
    [InlineData("Alt+Q", true, true)]
    [InlineData("F8", true, true)]
    [InlineData("Mouse5", true, true)]
    [InlineData("Shift+MiddleClick", true, true)]
    [InlineData("Q", false, false)]
    [InlineData("Shift+Q", false, false)]
    [InlineData("MiddleClick", false, false)]
    [InlineData("PageUp", false, true)]
    [InlineData("Num+", false, true)]
    public void KeysOthersNeedAreRefused(string text, bool anytime, bool whileZoomed)
    {
        Hotkey hotkey;
        Assert.True(Hotkey.TryParse(text, out hotkey));
        Assert.Equal(anytime, hotkey.Problem(false) == null);
        Assert.Equal(whileZoomed, hotkey.Problem(true) == null);
    }

    [Fact]
    public void UnsetHotkeySaysSo()
    {
        Assert.Equal("Not set", Hotkey.None.DisplayText);
        Assert.Null(Hotkey.None.Problem(false));
    }
}
