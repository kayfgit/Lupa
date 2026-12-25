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

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    // The pointers are to the structs above; prcDirty may be null.
    [StructLayout(LayoutKind.Sequential)]
    struct UPDATELAYEREDWINDOWINFO
    {
        public int cbSize;
        public IntPtr hdcDst, pptDst, psize, hdcSrc, pptSrc;
        public int crKey;
        public IntPtr pblend;
        public int dwFlags;
        public IntPtr prcDirty;
    }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO info);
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

    // The look, in on-screen pixels; the edge is the soft border between the circle and the dimming.
    double radiusOnScreen, edgeOnScreen;
    // 0 = no dimming, 255 = solid black.
    int dimAlpha;

    // What the windows currently show.
    double drawnLevel, drawnOpacity, drawnOuter;
    Rectangle drawnScreen;
    // The lowest zoom level the image is big enough for.
    double coveredLevel;
    // Size of the whole image; each half window shows half of its width.
    Size size;

    // The image, kept only while it's changing: at 1x it's four times the size of the screen.
    IntPtr memDc, bitmap, oldBitmap, bits;

    public void SetLook(double radius, double edge, double darkness)
    {
        radiusOnScreen = radius;
        edgeOnScreen = edge;
        dimAlpha = (int)Math.Round(255 * darkness / 100);
        // Forces a full redraw.
        FreeImage();
        drawnLevel = 0;
    }

    // Centers the clear circle on desktop point (x, y). The image is twice the size of the magnified
    // view with the circle in the middle, so it covers the view wherever the cursor is, and following
    // the cursor is just a window move; it's only redrawn when the zoom or opacity changes.
    //
    // targetLevel is where the zoom is heading. The image is made big enough for the whole way there,
    // so each frame only has to redraw the circle. Pass moving = false once the last frame is reached.
    public void Show(int x, int y, double level, double targetLevel, double opacity, bool moving, Rectangle screen)
    {
        // The halves meet at x. At 1x, a right half starting exactly at the screen's left edge would
        // cover the whole monitor, so keep the seam a pixel inside; a 1px shift isn't visible.
        x = Math.Max(x, screen.Left + 1);

        if (level != drawnLevel || opacity != drawnOpacity || screen != drawnScreen)
        {
            double lowest = Math.Min(level, targetLevel);
            bool newImage = bitmap == IntPtr.Zero || screen != drawnScreen || lowest < coveredLevel;
            if (newImage)
            {
                coveredLevel = lowest;
                size = new Size(2 * (int)Math.Ceiling(screen.Width / lowest) + 2, 2 * (int)Math.Ceiling(screen.Height / lowest) + 2);
                CreateImage();
            }
            Redraw(x, y - size.Height / 2, level, opacity, newImage);
            drawnLevel = level;
            drawnOpacity = opacity;
            drawnScreen = screen;
        }
        else
        {
            Move(x, y - size.Height / 2);
        }
        if (!moving) FreeImage();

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
        if (!visible) return;
        ShowWindow(left.Handle, SW_HIDE);
        ShowWindow(right.Handle, SW_HIDE);
        visible = false;
        FreeImage();
    }

    public void Destroy()
    {
        FreeImage();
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

    void CreateImage()
    {
        FreeImage();
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
            biWidth = size.Width,
            biHeight = -size.Height, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };
        IntPtr screenDc = GetDC(IntPtr.Zero);
        memDc = CreateCompatibleDC(screenDc);
        bitmap = CreateDIBSection(screenDc, ref header, 0, out bits, IntPtr.Zero, 0);
        oldBitmap = SelectObject(memDc, bitmap);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    void FreeImage()
    {
        if (bitmap == IntPtr.Zero) return;
        SelectObject(memDc, oldBitmap);
        DeleteObject(bitmap);
        DeleteDC(memDc);
        bitmap = IntPtr.Zero;
    }

    void Redraw(int seamX, int top, double level, double opacity, bool newImage)
    {
        int w = size.Width, h = size.Height;
        double radius = radiusOnScreen / level, edge = edgeOnScreen / level;
        var whole = new Rectangle(0, 0, w, h);
        // Only the circle changes, plus whatever it covered in the previous frame.
        int reach = (int)Math.Ceiling(Math.Max(radius + edge, drawnOuter)) + 1;
        var changed = newImage ? whole : Rectangle.Intersect(whole, new Rectangle(w / 2 - reach, h / 2 - reach, 2 * reach, 2 * reach));
        drawnOuter = radius + edge;

        FillPixels(bits, w, h, changed, radius, edge, dimAlpha);
        Upload(left, new Rectangle(0, 0, w / 2, h), changed, seamX - w / 2, top, opacity);
        Upload(right, new Rectangle(w / 2, 0, w / 2, h), changed, seamX, top, opacity);
    }

    // Shows the given part of the image in a half window, refreshing only what changed.
    void Upload(Half half, Rectangle part, Rectangle changed, int x, int y, double opacity)
    {
        changed.Intersect(part);
        changed.Offset(-part.X, -part.Y);
        var handles = new System.Collections.Generic.List<GCHandle>();
        Func<object, IntPtr> pin = value =>
        {
            handles.Add(GCHandle.Alloc(value, GCHandleType.Pinned));
            return handles[handles.Count - 1].AddrOfPinnedObject();
        };
        try
        {
            var info = new UPDATELAYEREDWINDOWINFO
            {
                cbSize = Marshal.SizeOf(typeof(UPDATELAYEREDWINDOWINFO)),
                hdcSrc = memDc,
                pptDst = pin(new POINT { X = x, Y = y }),
                psize = pin(new SIZE { CX = part.Width, CY = part.Height }),
                pptSrc = pin(new POINT { X = part.X, Y = part.Y }),
                pblend = pin(new BLENDFUNCTION { SourceConstantAlpha = (byte)Math.Round(255 * opacity), AlphaFormat = AC_SRC_ALPHA }),
                dwFlags = ULW_ALPHA,
                prcDirty = pin(new RECT { Left = changed.Left, Top = changed.Top, Right = changed.Right, Bottom = changed.Bottom }),
            };
            UpdateLayeredWindowIndirect(half.Handle, ref info);
        }
        finally
        {
            foreach (var handle in handles) handle.Free();
        }
    }

    // Draws one area of the image. Pixels are premultiplied BGRA; since the dimming is black, only the
    // alpha byte is set.
    internal static void FillPixels(IntPtr bits, int w, int h, Rectangle area, double radius, double edge, int dimAlpha)
    {
        double cx = w / 2.0, cy = h / 2.0, outer = radius + edge;

        var dimRow = new int[area.Width];
        for (int x = 0; x < area.Width; x++) dimRow[x] = dimAlpha << 24;
        var row = new int[area.Width];

        int x0 = Math.Max(area.Left, (int)(cx - outer)), x1 = Math.Min(area.Right, (int)Math.Ceiling(cx + outer));
        for (int y = area.Top; y < area.Bottom; y++)
        {
            IntPtr rowStart = new IntPtr(bits.ToInt64() + ((long)y * w + area.Left) * 4);
            double dy = y + 0.5 - cy;
            if (Math.Abs(dy) >= outer)
            {
                Marshal.Copy(dimRow, 0, rowStart, area.Width);
                continue;
            }

            Array.Copy(dimRow, row, area.Width);
            for (int x = x0; x < x1; x++)
            {
                double dx = x + 0.5 - cx;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double t = distance <= radius ? 0 : distance >= outer ? 1 : (distance - radius) / edge;
                t = t * t * (3 - 2 * t); // smoothstep for a softer edge
                row[x - area.Left] = (int)Math.Round(dimAlpha * t) << 24;
            }
            Marshal.Copy(row, 0, rowStart, area.Width);
        }
    }
}
