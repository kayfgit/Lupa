using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Xunit;

public class SpotlightTests
{
    static int[] Paint(int w, int h, params Tuple<Rectangle, double, double>[] steps)
    {
        var pixels = new int[w * h];
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            foreach (var step in steps)
                Spotlight.FillPixels(pin.AddrOfPinnedObject(), w, new Point(w / 2, h / 2), step.Item1, step.Item2, step.Item3, 200);
        }
        finally { pin.Free(); }
        return pixels;
    }

    static int Alpha(int pixel) { return (int)((uint)pixel >> 24); }

    [Fact]
    public void ClearInTheMiddleAndDimOutside()
    {
        var whole = new Rectangle(0, 0, 100, 60);
        var pixels = Paint(100, 60, Tuple.Create(whole, 10.0, 5.0));
        Assert.Equal(0, Alpha(pixels[30 * 100 + 50]));
        Assert.Equal(200, Alpha(pixels[0]));
        Assert.InRange(Alpha(pixels[30 * 100 + 62]), 1, 199);
    }

    [Fact]
    public void ZeroWidthEdgeIsSharp()
    {
        var pixels = Paint(100, 60, Tuple.Create(new Rectangle(0, 0, 100, 60), 10.0, 0.0));
        foreach (int pixel in pixels) Assert.True(Alpha(pixel) == 0 || Alpha(pixel) == 200);
    }

    // The image has to reach every corner of every monitor, and still cover them all from any cursor position
    // once the zoom has settled.
    [Theory]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(-1920, -200, 2944, 1080)] // a monitor to the left, higher than the main one
    [InlineData(-3840, -2160, 7680, 4320)]
    public void ReachesAllMonitors(int left, int top, int width, int height)
    {
        var screen = new Rectangle(left, top, width, height);
        foreach (double level in new[] { 1, 1.37, 2, 20 })
            foreach (var cursor in new[] { screen.Location, new Point(screen.Right - 1, screen.Bottom - 1), Point.Empty })
                foreach (var reach in new[] { Spotlight.ReachFrom(cursor, screen, level), Spotlight.ReachFromAnywhere(screen, level) })
                {
                    // What's visible: the screens, shrunk towards the cursor.
                    Assert.True(cursor.X - reach.Left <= cursor.X + (screen.Left - cursor.X) / level);
                    Assert.True(cursor.Y - reach.Top <= cursor.Y + (screen.Top - cursor.Y) / level);
                    Assert.True(cursor.X + reach.Right >= cursor.X + (screen.Right - cursor.X) / level);
                    Assert.True(cursor.Y + reach.Bottom >= cursor.Y + (screen.Bottom - cursor.Y) / level);
                }
    }

    // Animation frames only redraw the area around the circle; the result has to be the same as a full redraw.
    [Fact]
    public void RedrawingJustTheCircleMatchesAFullRedraw()
    {
        var whole = new Rectangle(0, 0, 100, 60);
        var full = Paint(100, 60, Tuple.Create(whole, 8.0, 4.0));
        var partial = Paint(100, 60, Tuple.Create(whole, 16.0, 4.0), Tuple.Create(new Rectangle(29, 9, 42, 42), 8.0, 4.0));
        Assert.Equal(full, partial);
    }
}
