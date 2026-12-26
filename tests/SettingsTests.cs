using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Xunit;

public class SettingsTests
{
    [Fact]
    public void DefaultsMatchWhatLupaAlwaysDid()
    {
        var settings = new Settings();
        Assert.Equal("Alt+Q", settings.ZoomHotkey.ToString());
        Assert.False(settings.HoldToZoom);
        Assert.Equal(2, settings.InitialZoom());
        Assert.Equal(1.25, settings.StepFactor);
        Assert.False(settings.RememberZoom);
        Assert.True(settings.ShowCursor);
    }

    [Fact]
    public void EverythingSurvivesARoundTripInAnyLocale()
    {
        var before = Thread.CurrentThread.CurrentCulture;
        // Portuguese writes 2,5 for 2.5.
        Thread.CurrentThread.CurrentCulture = new CultureInfo("pt-BR");
        try
        {
            var settings = new Settings
            {
                ZoomHotkey = new Hotkey(Modifiers.None, Keys.XButton1),
                ZoomInHotkey = new Hotkey(Modifiers.None, Keys.PageUp),
                ZoomOutHotkey = new Hotkey(Modifiers.None, Keys.PageDown),
                SpotlightHotkey = new Hotkey(Modifiers.Ctrl | Modifiers.Alt, Keys.S),
                HoldToZoom = true,
                StartZoom = 2.5,
                MinZoom = 1.5,
                MaxZoom = 12,
                RememberZoom = true,
                LastZoom = 3.75,
                ScrollToZoom = false,
                ScrollStep = 40,
                SmoothZoom = false,
                ShowCursor = false,
                Spotlight = false,
                SpotlightRadius = 300,
                SpotlightEdge = 0,
                SpotlightDarkness = 80,
            };
            var read = Settings.Parse(settings.Serialize());
            foreach (var field in typeof(Settings).GetFields())
                Assert.Equal(field.GetValue(settings), field.GetValue(read));
        }
        finally { Thread.CurrentThread.CurrentCulture = before; }
    }

    [Fact]
    public void BadValuesFallBackToSafeOnes()
    {
        var settings = Settings.Parse(
            "zoom_hotkey = Q\nzoom_in_hotkey = banana\nstart_zoom = lots\nmax_zoom = 9999\nmin_zoom = -4\n" +
            "spotlight_darkness_percent = NaN\nhold_to_zoom = maybe\nunknown = 1\ngarbage\n# spotlight = false\n");
        Assert.Equal("Alt+Q", settings.ZoomHotkey.ToString());
        Assert.False(settings.ZoomInHotkey.IsSet);
        Assert.Equal(2, settings.StartZoom);
        Assert.Equal(20, settings.MaxZoom);
        Assert.Equal(1, settings.MinZoom);
        Assert.Equal(67, settings.SpotlightDarkness);
        Assert.False(settings.HoldToZoom);
        Assert.True(settings.Spotlight);
    }

    [Fact]
    public void ZoomHotkeyCannotBeEmptyButOthersCan()
    {
        var settings = Settings.Parse("zoom_hotkey =\nspotlight_hotkey =\n");
        Assert.Equal("Alt+Q", settings.ZoomHotkey.ToString());
        Assert.False(settings.SpotlightHotkey.IsSet);
    }

    [Theory]
    [InlineData(false, 6, 2)]
    [InlineData(true, 6, 6)]
    [InlineData(true, 1, 2)] // left at 1x
    [InlineData(true, 0, 2)] // never zoomed
    [InlineData(true, 15, 10)] // above the limit since lowered
    public void RememberedZoomIsUsedOnlyWhenItMakesSense(bool remember, double last, double expected)
    {
        var settings = new Settings { RememberZoom = remember, LastZoom = last, MaxZoom = 10 };
        Assert.Equal(expected, settings.InitialZoom());
    }

    [Fact]
    public void LimitsStayInOrder()
    {
        var settings = new Settings { MinZoom = 8, MaxZoom = 3, StartZoom = 2 };
        settings.Normalize();
        Assert.True(settings.MinZoom <= settings.StartZoom && settings.StartZoom <= settings.MaxZoom);
    }

    [Fact]
    public void SavesAndLoadsCreatingTheFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "lupa-test-" + Guid.NewGuid());
        string path = Path.Combine(folder, "Lupa", "Lupa.ini");
        try
        {
            Assert.Equal(2, Settings.Load(path).StartZoom);
            Assert.True(Settings.Write(path, new Settings { StartZoom = 4 }.Serialize()));
            Assert.Equal(4, Settings.Load(path).StartZoom);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void FileNextToTheExeWins()
    {
        string folder = Path.Combine(Path.GetTempPath(), "lupa-test-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            Assert.NotEqual(folder, Path.GetDirectoryName(Settings.FindPath(folder)));
            File.WriteAllText(Path.Combine(folder, "Lupa.ini"), "");
            Assert.Equal(folder, Path.GetDirectoryName(Settings.FindPath(folder)));
        }
        finally { Directory.Delete(folder, true); }
    }
}
