using System;
using System.Drawing;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Xunit;

// Drives the real window's controls without showing it.
public class SettingsWindowTests
{
    static void OnUiThread(Action test)
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    static T Find<T>(Control parent, string name) where T : Control
    {
        return All(parent).OfType<T>().First(c => c.AccessibleName != null && c.AccessibleName.StartsWith(name, StringComparison.Ordinal));
    }

    static System.Collections.Generic.IEnumerable<Control> All(Control parent)
    {
        return parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(All(c)));
    }

    [Fact]
    public void RecordingAHotkeyAppliesIt()
    {
        OnUiThread(() =>
        {
            var settings = new Settings();
            int changes = 0;
            using (var window = new SettingsWindow(settings, SystemIcons.Application) { Changed = () => changes++ })
            {
                var box = Find<HotkeyBox>(window, "Zoom hotkey");
                box.Recorded(new Hotkey(Modifiers.Ctrl | Modifiers.Alt, Keys.Z));
                Assert.Equal("Ctrl+Alt+Z", settings.ZoomHotkey.ToString());
                Assert.Equal("Ctrl+Alt+Z", box.Text);
                Assert.Equal(1, changes);
            }
        });
    }

    [Fact]
    public void HotkeysThatCannotWorkAreRefused()
    {
        OnUiThread(() =>
        {
            var settings = new Settings();
            var taken = new Hotkey(Modifiers.Win, Keys.E);
            using (var window = new SettingsWindow(settings, SystemIcons.Application) { IsHotkeyFree = h => !h.Equals(taken) })
            {
                var zoom = Find<HotkeyBox>(window, "Zoom hotkey");
                zoom.Recorded(new Hotkey(Modifiers.None, Keys.A)); // would break typing
                zoom.Recorded(taken);
                zoom.Recorded(Hotkey.None); // zoom always needs one
                Assert.Equal("Alt+Q", settings.ZoomHotkey.ToString());

                var spotlight = Find<HotkeyBox>(window, "Spotlight on or off");
                spotlight.Recorded(settings.ZoomHotkey); // already used by zoom
                Assert.False(settings.SpotlightHotkey.IsSet);
                spotlight.Recorded(new Hotkey(Modifiers.None, Keys.F9));
                Assert.Equal("F9", settings.SpotlightHotkey.ToString());
                spotlight.Recorded(Hotkey.None);
                Assert.False(settings.SpotlightHotkey.IsSet);
            }
        });
    }

    [Fact]
    public void HotkeysArePausedUntilTheNewOneIsReleased()
    {
        OnUiThread(() =>
        {
            bool paused = false;
            using (var window = new SettingsWindow(new Settings(), SystemIcons.Application) { PauseHotkeys = p => paused = p })
            {
                var box = Find<HotkeyBox>(window, "Zoom hotkey");
                box.PerformClickForTest();
                Assert.True(paused);
                box.KeyPressed(Keys.F8);
                Assert.True(paused);
                var release = Message.Create(IntPtr.Zero, 0x101, (IntPtr)Keys.F8, IntPtr.Zero);
                Assert.True(box.PreProcessMessage(ref release));
                Assert.False(paused);
                Assert.Equal("F8", box.Text);
            }
        });
    }

    [Fact]
    public void SwitchesAndSlidersChangeTheirSetting()
    {
        OnUiThread(() =>
        {
            var settings = new Settings();
            using (var window = new SettingsWindow(settings, SystemIcons.Application) { Changed = settings.Normalize })
            {
                Find<Switch>(window, "Remember the last zoom").Checked = true;
                Assert.True(settings.RememberZoom);
                Find<Choice>(window, "Zoom only while holding").Checked = true;
                Assert.True(settings.HoldToZoom);
                Find<Switch>(window, "Show the mouse cursor").Checked = false;
                Assert.False(settings.ShowCursor);

                // Raising the smallest zoom pushes the starting zoom up, and its slider follows.
                Find<Slider>(window, "Smallest zoom").Moved(4);
                Assert.Equal(4, settings.StartZoom);
                Assert.Equal(4, Find<Slider>(window, "Starting zoom").Value);

                All(window).OfType<FlatButton>().First(b => b.Text == "Reset to defaults").PerformClickForTest();
                Assert.False(settings.RememberZoom);
                Assert.False(settings.HoldToZoom);
                Assert.True(settings.ShowCursor);
                Assert.Equal(2, settings.StartZoom);
                Assert.False(Find<Switch>(window, "Remember the last zoom").Checked);
            }
        });
    }

    // What Windows sends when the window is dragged to a monitor with different scaling.
    [Theory]
    // Small sizes, because Windows limits windows to the size of the screens, and CI has a small one.
    [InlineData(72, 96)]
    [InlineData(96, 72)]
    public void ResizesForTheMonitorItIsOn(int from, int to)
    {
        OnUiThread(() =>
        {
            using (var window = new SettingsWindow(new Settings(), SystemIcons.Application))
            {
                ChangeDpi(window, from);
                var before = window.ClientSize;
                ChangeDpi(window, to);
                Assert.InRange(window.ClientSize.Width, before.Width * to / from - 4, before.Width * to / from + 4);
                Assert.InRange(window.ClientSize.Height, before.Height * to / from - 12, before.Height * to / from + 12);
                Assert.Equal(new Point(-1500, 40), window.Location);
                // Nothing is cut off, and there's still just one of everything.
                Assert.All(window.Controls.Cast<Control>(), c => Assert.True(window.ClientRectangle.Contains(c.Bounds), c.Text + c.AccessibleName));
                Assert.Equal(4, All(window).OfType<HotkeyBox>().Count());
            }
        });
    }

    // A small laptop with large scaling: the window is taller than the screen, so it scrolls.
    [Fact]
    public void FitsOnASmallScreen()
    {
        OnUiThread(() =>
        {
            using (var window = new SettingsWindow(new Settings(), SystemIcons.Application) { AvailableSize = () => new Size(900, 400) })
            {
                ChangeDpi(window, 96);
                Assert.InRange(window.Width, 800, 900);
                Assert.InRange(window.Height, 300, 400);
                // Everything can be scrolled to, without having to scroll sideways.
                Assert.True(window.VerticalScroll.Visible);
                Assert.False(window.HorizontalScroll.Visible);
                Assert.True(window.DisplayRectangle.Height >= window.Controls.Cast<Control>().Max(c => c.Bottom));

                // Rebuilding while scrolled down doesn't misplace anything.
                int top = window.Controls.Cast<Control>().Min(c => c.Top);
                window.AutoScrollPosition = new Point(0, 100);
                ChangeDpi(window, 96);
                Assert.Equal(top, window.Controls.Cast<Control>().Min(c => c.Top));
            }
        });
    }

    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, int[] suggested);

    static void ChangeDpi(Form window, int dpi)
    {
        const int WM_DPICHANGED = 0x02E0;
        SendMessage(window.Handle, WM_DPICHANGED, (IntPtr)(dpi | dpi << 16), new[] { -1500, 40, -500, 700 });
    }

    [Fact]
    public void ZoomSliderIsEvenInMultiples()
    {
        OnUiThread(() =>
        {
            using (var slider = new Slider(new Theme(), 1) { Minimum = 1, Maximum = 16, Step = 0.25, Multiplying = true })
            {
                Assert.Equal(4, slider.ValueAt(0.5));
                Assert.Equal(0.5, slider.PositionOf(4), 6);
                Assert.Equal(1, slider.ValueAt(-1));
                Assert.Equal(16, slider.ValueAt(2));
            }
        });
    }
}

static class ButtonExtensions
{
    // Button.PerformClick does nothing while its window isn't visible.
    public static void PerformClickForTest(this Button button)
    {
        typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Invoke(button, new object[] { EventArgs.Empty });
    }
}
