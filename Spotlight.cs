using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Dims everything except a circle around the cursor, using click-through, always-on-top windows.
// Fullscreen magnification scales these windows along with everything else, so they are sized and
// positioned in unmagnified desktop coordinates, shrunk by the zoom level to look right on screen.
//
// The dimming is split into a left and a right window that meet at the cursor. Windows treats a
// single window covering a whole monitor as a fullscreen app, and moving one makes the taskbar flip
// above and below it dozens of times a second (visible as taskbar flicker). Neither half can cover
// the monitor.
class Spotlight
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
    // Window property the shell checks before treating a window as fullscreen.
    const string NonRudeProperty = "NonRudeHWND";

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
    [DllImport("user32.dll")] static extern IntPtr BeginDeferWindowPos(int count);
    [DllImport("user32.dll")] static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool EndDeferWindowPos(IntPtr batch);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr hwnd, string name);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    class Half : NativeWindow
    {
        public Half()
        {
            CreateHandle(new CreateParams
            {
                Style = WS_POPUP,
                ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            });
            // Also tell the shell not to treat this window as fullscreen. Must be set before it's first shown.
            SetProp(Handle, NonRudeProperty, new IntPtr(1));
        }

        public void Destroy()
        {
            RemoveProp(Handle, NonRudeProperty);
            DestroyHandle();
        }
    }

    readonly Half left = new Half(), right = new Half();
    bool visible;
    double drawnLevel;
    Rectangle drawnScreen;
    // Size of the whole image; each half window shows half of its width.
    Size size;

    // Centers the clear circle on desktop point (x, y). The image is twice the size of the magnified
    // view with the circle in the middle, so it covers the view wherever the cursor is, and following
    // the cursor is just a window move; it's only redrawn when the zoom changes.
    public void Show(int x, int y, double level, Rectangle screen)
    {
        // The halves meet at x. At 1x, a right half starting exactly at the screen's left edge would
        // cover the whole monitor, so keep the seam a pixel inside; a 1px shift isn't visible.
        x = Math.Max(x, screen.Left + 1);

        if (level != drawnLevel || screen != drawnScreen)
        {
            size = new Size(2 * (int)Math.Ceiling(screen.Width / level) + 2, 2 * (int)Math.Ceiling(screen.Height / level) + 2);
            Redraw(x, y - size.Height / 2, level);
            drawnLevel = level;
            drawnScreen = screen;
        }
        else
        {
            Move(x, y - size.Height / 2);
        }

        if (!visible)
        {
            foreach (var half in new[] { left, right })
            {
                SetWindowPos(half.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                ShowWindow(half.Handle, SW_SHOWNOACTIVATE);
            }
            visible = true;
        }
    }

    public void Hide()
    {
        ShowWindow(left.Handle, SW_HIDE);
        ShowWindow(right.Handle, SW_HIDE);
        visible = false;
    }

    public void Destroy()
    {
        left.Destroy();
        right.Destroy();
    }

    // Moves both halves in one batch so the seam between them never shows.
    void Move(int seamX, int top)
    {
        const uint flags = SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE;
        IntPtr batch = BeginDeferWindowPos(2);
        batch = DeferWindowPos(batch, left.Handle, IntPtr.Zero, seamX - size.Width / 2, top, 0, 0, flags);
        batch = DeferWindowPos(batch, right.Handle, IntPtr.Zero, seamX, top, 0, 0, flags);
        if (batch != IntPtr.Zero) EndDeferWindowPos(batch);
    }

    void Redraw(int seamX, int top, double level)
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
            Upload(left, screenDc, memDc, seamX - w / 2, top, 0);
            Upload(right, screenDc, memDc, seamX, top, w / 2);
        }
        finally
        {
            SelectObject(memDc, oldBitmap);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // Shows the half of the image starting at sourceX in the given half window.
    void Upload(Half half, IntPtr screenDc, IntPtr memDc, int x, int y, int sourceX)
    {
        var position = new POINT { X = x, Y = y };
        var dimensions = new SIZE { CX = size.Width / 2, CY = size.Height };
        var source = new POINT { X = sourceX };
        var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(half.Handle, screenDc, ref position, ref dimensions, memDc, ref source, 0, ref blend, ULW_ALPHA);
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
