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
                Spotlight.FillPixels(pin.AddrOfPinnedObject(), w, h, step.Item1, step.Item2, step.Item3, 200);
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
