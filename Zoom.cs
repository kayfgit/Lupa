using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Program
{
    const uint HotkeyModifiers = MOD_ALT;
    const Keys HotkeyKey = Keys.Q;
    const string HotkeyText = "Alt+Q";

    const double DefaultZoomLevel = 2.0;
    const double MinZoomLevel = 1.0;
    const double MaxZoomLevel = 20.0;
    // Zoom multiplier per wheel notch (120 delta units).
    const double ZoomStepPerNotch = 1.25;

    const int HotkeyId = 1;
    const uint MOD_ALT = 0x0001;
    const uint MOD_NOREPEAT = 0x4000;
    const int WM_HOTKEY = 0x0312;
    const int WM_MOUSEMOVE = 0x0200;
    const int WM_MOUSEWHEEL = 0x020A;
    const int WM_APP_UPDATE = 0x8001;
    const int WH_MOUSE_LL = 14;
    const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("Magnification.dll")] static extern bool MagInitialize();
    [DllImport("Magnification.dll")] static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] static extern bool MagSetFullscreenTransform(float magLevel, int xOffset, int yOffset);

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    static bool zoomed;
    static double level = 1.0;
    static bool updatePending;
    static IntPtr mouseHook;
    // Held in a field so the delegate isn't garbage collected while the hook is installed.
    static readonly LowLevelMouseProc mouseProc = MouseHookProc;
    static MessageWindow window;
    static Spotlight spotlight;

    class MessageWindow : NativeWindow
    {
        public MessageWindow() { CreateHandle(new CreateParams()); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                ToggleZoom();
            }
            else if (m.Msg == WM_APP_UPDATE)
            {
                updatePending = false;
                if (zoomed) UpdateView();
            }
            base.WndProc(ref m);
        }
    }

    static void ToggleZoom()
    {
        if (zoomed)
        {
            ZoomOut();
            return;
        }

        zoomed = true;
        level = DefaultZoomLevel;
        UpdateView();
        // The mouse only drives the zoom while zoomed in, so normal scrolling is untouched otherwise.
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, GetModuleHandle(null), 0);
    }

    static void ZoomOut()
    {
        // Hide the spotlight before unzooming so it never shows at the wrong size.
        spotlight.Hide();
        MagSetFullscreenTransform(1.0f, 0, 0);
        if (mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }
        level = 1.0;
        zoomed = false;
    }

    // Pans the magnified view so it follows the cursor, then moves the spotlight onto it.
    static void UpdateView()
    {
        POINT p;
        GetCursorPos(out p);
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN), vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        // Offsets are the top-left of the magnified region, in unmagnified desktop coordinates.
        // Scaling the cursor's position across the desktop onto the pannable range keeps the cursor
        // on screen where it would be unzoomed, with the content under it magnified around it.
        double offsetX = vx + (p.X - vx) * (1 - 1 / level);
        double offsetY = vy + (p.Y - vy) * (1 - 1 / level);
        MagSetFullscreenTransform((float)level, (int)Math.Round(offsetX), (int)Math.Round(offsetY));

        spotlight.Show(p.X, p.Y, level, new Size(vw, vh));
    }

    // Mouse events can arrive far faster than the screen refreshes, so collapse them into
    // one pending update that runs after the hook returns.
    static void RequestUpdate()
    {
        if (updatePending) return;
        updatePending = true;
        PostMessage(window.Handle, WM_APP_UPDATE, IntPtr.Zero, IntPtr.Zero);
    }

    static IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && zoomed)
        {
            int msg = wParam.ToInt32();
            if (msg == WM_MOUSEMOVE)
            {
                RequestUpdate();
            }
            else if (msg == WM_MOUSEWHEEL)
            {
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                int delta = (short)(info.mouseData >> 16);
                // Zooming all the way out stays in zoom mode (spotlight and wheel control stay on)
                // until the hotkey is pressed again.
                level = Math.Max(MinZoomLevel, Math.Min(MaxZoomLevel, level * Math.Pow(ZoomStepPerNotch, delta / 120.0)));
                RequestUpdate();

                // Swallow the scroll so the window under the cursor doesn't also scroll.
                return (IntPtr)1;
            }
        }
        return CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    [STAThread]
    static void Main()
    {
        // Per-monitor DPI aware (v2) so cursor coordinates are real pixels.
        SetProcessDpiAwarenessContext(new IntPtr(-4));

        if (!MagInitialize())
        {
            MessageBox.Show("Failed to initialize the Windows Magnification API.", "Zoom");
            return;
        }

        window = new MessageWindow();
        if (!RegisterHotKey(window.Handle, HotkeyId, HotkeyModifiers | MOD_NOREPEAT, (uint)HotkeyKey))
        {
            MessageBox.Show("Could not register the hotkey " + HotkeyText + ". Is Zoom already running, or is another app using it?", "Zoom");
            MagUninitialize();
            return;
        }
        spotlight = new Spotlight();

        var tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Zoom (" + HotkeyText + ", scroll to adjust)",
            Visible = true,
        };
        tray.ContextMenu = new ContextMenu(new[] { new MenuItem("Exit", (s, e) => Application.Exit()) });

        Application.Run();

        ZoomOut();
        UnregisterHotKey(window.Handle, HotkeyId);
        MagUninitialize();
        tray.Visible = false;
        spotlight.DestroyHandle();
        window.DestroyHandle();
    }
}
