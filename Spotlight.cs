using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A click-through, always-on-top window that dims everything except a circle around the cursor.
// Fullscreen magnification scales this window along with everything else, so it is sized and
// positioned in unmagnified desktop coordinates, shrunk by the zoom level to look right on screen.
class Spotlight : NativeWindow
{
    const int RadiusOnScreen = 200;
    // Width of the soft edge between the clear circle and the dimmed area.
    const int FeatherOnScreen = 40;
    // 0 = no dimming, 255 = solid black.
    const int DimAlpha = 170;

    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80;
    const int WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    const int ULW_ALPHA = 2;
    const byte AC_SRC_ALPHA = 1;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int CX, CY; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    bool visible;
    double drawnLevel;
    Size drawnScreen;
    Size size;

    public Spotlight()
    {
        CreateHandle(new CreateParams
        {
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        });
    }

    // Centers the clear circle on desktop point (x, y). The window is twice the size of the
    // magnified view with the circle in the middle, so it covers the view wherever the cursor is,
    // and following the cursor is just a window move; it's only redrawn when the zoom changes.
    public void Show(int x, int y, double level, Size screen)
    {
        if (level != drawnLevel || screen != drawnScreen)
        {
            size = new Size(2 * (int)Math.Ceiling(screen.Width / level) + 2, 2 * (int)Math.Ceiling(screen.Height / level) + 2);
            Redraw(x - size.Width / 2, y - size.Height / 2, level);
            drawnLevel = level;
            drawnScreen = screen;
        }
        else
        {
            SetWindowPos(Handle, IntPtr.Zero, x - size.Width / 2, y - size.Height / 2, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        if (!visible)
        {
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
            visible = true;
        }
    }

    public void Hide()
    {
        ShowWindow(Handle, SW_HIDE);
        visible = false;
    }

    void Redraw(int left, int top, double level)
    {
        int w = size.Width, h = size.Height;
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
            biWidth = w,
            biHeight = -h, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr bits;
        IntPtr bitmap = CreateDIBSection(screenDc, ref header, 0, out bits, IntPtr.Zero, 0);
        IntPtr oldBitmap = SelectObject(memDc, bitmap);
        try
        {
            FillPixels(bits, w, h, RadiusOnScreen / level, FeatherOnScreen / level);

            var position = new POINT { X = left, Y = top };
            var dimensions = new SIZE { CX = w, CY = h };
            var source = new POINT();
            var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(Handle, screenDc, ref position, ref dimensions, memDc, ref source, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, oldBitmap);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // Pixels are premultiplied BGRA; since the dimming is black, only the alpha byte is set.
    static void FillPixels(IntPtr bits, int w, int h, double radius, double feather)
    {
        double cx = w / 2.0, cy = h / 2.0, outer = radius + feather;

        var dimRow = new int[w];
        for (int x = 0; x < w; x++) dimRow[x] = DimAlpha << 24;
        var row = new int[w];

        int x0 = Math.Max(0, (int)(cx - outer)), x1 = Math.Min(w, (int)Math.Ceiling(cx + outer));
        for (int y = 0; y < h; y++)
        {
            IntPtr rowStart = bits + y * w * 4;
            double dy = y + 0.5 - cy;
            if (Math.Abs(dy) >= outer)
            {
                Marshal.Copy(dimRow, 0, rowStart, w);
                continue;
            }

            Array.Copy(dimRow, row, w);
            for (int x = x0; x < x1; x++)
            {
                double dx = x + 0.5 - cx;
                double t = Math.Max(0, Math.Min(1, (Math.Sqrt(dx * dx + dy * dy) - radius) / feather));
                t = t * t * (3 - 2 * t); // smoothstep for a softer edge
                row[x] = (int)Math.Round(DimAlpha * t) << 24;
            }
            Marshal.Copy(row, 0, rowStart, w);
        }
    }
}
