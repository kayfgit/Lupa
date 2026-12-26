// Checks Lupa on several monitors, by driving the real app. Meant for CI, where the monitors are virtual
// (see .github/workflows/monitors.yml): it rearranges the screens and takes over the mouse and keyboard.
//
// Every monitor shows a pattern in which each pixel's color says where it is on the desktop. After
// zooming, reading the screen back therefore tells exactly which spot is shown where.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Monitors
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string device, int index, ref DISPLAY_DEVICE info, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE mode, IntPtr hwnd, int flags, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string device, IntPtr mode, IntPtr hwnd, int flags, IntPtr param);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, int modifiers, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rectangle ltrb);

    static int failures, checks;
    static readonly List<Form> pads = new List<Form>();
    static string lupa, folder;

    static void Check(string name, bool ok, string detail = "")
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine("  " + (ok ? "ok    " : "FAIL  ") + name + (ok && detail.Length > 60 ? "" : "  " + detail));
    }

    static void Pump(int ms)
    {
        var watch = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(2); } while (watch.ElapsedMilliseconds < ms);
    }

    static List<string> Devices()
    {
        var names = new List<string>();
        for (int i = 0; ; i++)
        {
            var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, i, ref device, 0)) return names;
            if ((device.StateFlags & 8) != 0) continue; // mirroring driver
            Console.WriteLine("device " + device.DeviceName + " " + device.DeviceString + " state " + device.StateFlags);
            names.Add(device.DeviceName);
        }
    }

    // The first rectangle is the primary monitor, at 0,0. Monitors beyond the list are switched off.
    static bool Arrange(List<string> devices, params Rectangle[] layout)
    {
        const int DM_POSITION = 0x20, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000;
        const int CDS_UPDATEREGISTRY = 1, CDS_SET_PRIMARY = 0x10, CDS_NORESET = 0x10000000;
        for (int i = 0; i < devices.Count; i++)
        {
            var r = i < layout.Length ? layout[i] : Rectangle.Empty;
            var mode = new DEVMODE
            {
                dmSize = (short)Marshal.SizeOf<DEVMODE>(),
                dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT,
                dmPositionX = r.X,
                dmPositionY = r.Y,
                dmPelsWidth = r.Width,
                dmPelsHeight = r.Height,
            };
            int result = ChangeDisplaySettingsEx(devices[i], ref mode, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET | (i == 0 ? CDS_SET_PRIMARY : 0), IntPtr.Zero);
            if (result != 0) Console.WriteLine("  " + devices[i] + " " + r + " -> " + result);
        }
        ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        Pump(2500);
        var actual = Screen.AllScreens.Select(s => s.Bounds).ToList();
        Console.WriteLine("  screens: " + string.Join("  ", actual));
        return layout.All(actual.Contains) && actual.Count == layout.Length;
    }

    // 8 px cells; red and green count cells within 2048 px, blue says which 2048 px block.
    static Color ColorAt(int x, int y)
    {
        x += 8192; y += 8192;
        return Color.FromArgb(x / 8 % 256, y / 8 % 256, (x / 2048 % 8) * 8 + y / 2048 % 8 + 128);
    }

    static Point PositionOf(Color c)
    {
        int blocks = c.B - 128;
        return new Point((blocks / 8) * 2048 + c.R * 8 + 4 - 8192, (blocks % 8) * 2048 + c.G * 8 + 4 - 8192);
    }

    static void ShowPads(bool white)
    {
        foreach (var pad in pads) pad.Dispose();
        pads.Clear();
        foreach (var screen in Screen.AllScreens)
        {
            var r = screen.Bounds;
            var image = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.White);
                if (!white)
                    for (int x = r.Left - ((r.Left % 8) + 8) % 8; x < r.Right; x += 8)
                        for (int y = r.Top - ((r.Top % 8) + 8) % 8; y < r.Bottom; y += 8)
                            using (var brush = new SolidBrush(ColorAt(x, y))) g.FillRectangle(brush, x - r.Left, y - r.Top, 8, 8);
            }
            // One pixel short of the monitor, so Windows doesn't take it for a fullscreen app and hide the taskbar.
            var pad = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(r.X, r.Y, r.Width, r.Height - 1), BackgroundImage = image, BackgroundImageLayout = ImageLayout.None, ShowInTaskbar = false };
            pad.Show();
            pad.Bounds = new Rectangle(r.X, r.Y, r.Width, r.Height - 1);
            pads.Add(pad);
        }
        Pump(400);
    }

    static void MoveMouse(Point p)
    {
        var v = SystemInformation.VirtualScreen;
        // MOVE | ABSOLUTE | VIRTUALDESK
        mouse_event(0xC001, (int)Math.Ceiling((p.X - v.X) * 65536.0 / v.Width), (int)Math.Ceiling((p.Y - v.Y) * 65536.0 / v.Height), 0, UIntPtr.Zero);
        Pump(120);
    }

    static void Press(byte key)
    {
        foreach (byte k in new byte[] { 17, 18, key }) keybd_event(k, 0, 0, UIntPtr.Zero);
        Pump(30);
        foreach (byte k in new byte[] { key, 18, 17 }) keybd_event(k, 0, 2, UIntPtr.Zero);
        Pump(600);
    }

    const byte ZoomKey = 0x86, SpotlightKey = 0x85; // F23, F22

    static Process StartLupa(string options, string arguments = "--startup")
    {
        File.WriteAllText(Path.Combine(folder, "Lupa.ini"), "zoom_hotkey = Ctrl+Alt+F23\nspotlight_hotkey = Ctrl+Alt+F22\nsmooth_zoom = false\n" + options);
        var process = Process.Start(new ProcessStartInfo(lupa, arguments) { UseShellExecute = false });
        Pump(3500);
        return process;
    }

    static void StopLupa(Process process)
    {
        PostMessage(FindWindow(null, "LupaMessageWindow"), 0x10, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 100 && !process.HasExited; i++) Pump(50);
        Check("closes", process.HasExited);
        if (!process.HasExited) process.Kill();
        Pump(300);
    }

    static Bitmap Capture()
    {
        var v = SystemInformation.VirtualScreen;
        var image = new Bitmap(v.Width, v.Height);
        using (var g = Graphics.FromImage(image)) g.CopyFromScreen(v.Location, Point.Empty, v.Size);
        return image;
    }

    static void Save(Bitmap image, string name)
    {
        using (var small = new Bitmap(image, image.Width / 3, image.Height / 3)) small.Save(Path.Combine(folder, name + ".png"));
    }

    // Spots spread over a monitor, away from the taskbar.
    static IEnumerable<Point> Spots(Rectangle r, params double[] at)
    {
        foreach (double x in at) foreach (double y in at)
            yield return new Point(r.X + (int)(r.Width * x), r.Y + (int)(r.Height * y));
    }

    static void CheckZoom(string layout, double level)
    {
        ShowPads(false);
        var process = StartLupa("spotlight = false\nstart_zoom = " + level.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        MoveMouse(new Point(300, 300));
        Press(ZoomKey);
        var v = SystemInformation.VirtualScreen;
        int n = 0;
        foreach (var screen in Screen.AllScreens)
        {
            foreach (var cursor in Spots(screen.Bounds, 0.02, 0.5, 0.9))
            {
                MoveMouse(cursor);
                var at = Cursor.Position;
                double worst = 0;
                string detail = "";
                using (var image = Capture())
                {
                    foreach (var other in Screen.AllScreens)
                        foreach (var spot in Spots(other.Bounds, 0.05, 0.35, 0.65, 0.85))
                        {
                            // What's under the cursor stays put; everything else grows away from it.
                            var expected = new PointF((float)(at.X + (spot.X - at.X) / level), (float)(at.Y + (spot.Y - at.Y) / level));
                            var on = Screen.AllScreens.FirstOrDefault(s => Rectangle.Inflate(s.Bounds, -20, -70).Contains(Point.Round(expected)));
                            if (on == null) continue; // the gap beside a smaller monitor, or a taskbar
                            var shown = PositionOf(image.GetPixel(spot.X - v.X, spot.Y - v.Y));
                            double off = Math.Max(Math.Abs(shown.X - expected.X), Math.Abs(shown.Y - expected.Y));
                            if (off > worst) { worst = off; detail = "at " + spot + " shows " + shown + ", expected " + expected; }
                        }
                    if (n++ == 0) Save(image, layout + "-zoom");
                }
                Check("zoom " + level + "x, cursor " + at.X + "," + at.Y, worst <= 12, "off by " + worst.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " px " + (worst > 12 ? detail : ""));
            }
        }
        Press(ZoomKey);
        StopLupa(process);
    }

    // The dimming is made of several windows. If they overlap, leave a gap or aren't equally dark, some pixels
    // are brighter or darker than the rest. Returns the difference, and where.
    static int Unevenness(Bitmap image, Point cursor, double level, out string detail)
    {
        var v = SystemInformation.VirtualScreen;
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var pixels = new int[image.Width * image.Height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        image.UnlockBits(data);
        int least = 255, most = 0;
        Point leastAt = Point.Empty, mostAt = Point.Empty;
        foreach (var screen in Screen.AllScreens)
            for (int y = screen.Bounds.Top; y < screen.Bounds.Bottom; y++)
                for (int x = screen.Bounds.Left; x < screen.Bounds.Right; x++)
                {
                    long dx = x - cursor.X, dy = y - cursor.Y;
                    if (dx * dx + dy * dy < 250 * 250) continue; // the circle and its soft edge
                    var source = new Point((int)(cursor.X + dx / level), (int)(cursor.Y + dy / level));
                    if (!Screen.AllScreens.Any(s => Rectangle.Inflate(s.Bounds, -2, -60).Contains(source))) continue;
                    int brightness = pixels[(y - v.Y) * image.Width + x - v.X] >> 8 & 255;
                    if (brightness < least) { least = brightness; leastAt = new Point(x, y); }
                    if (brightness > most) { most = brightness; mostAt = new Point(x, y); }
                }
        detail = least + " at " + leastAt + ", " + most + " at " + mostAt;
        return most - least;
    }

    static void CheckSpotlight(string layout, double level)
    {
        bool zoomed = level != 1;
        ShowPads(true);
        var process = StartLupa("start_zoom = " + level.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\nsmooth_zoom = true\n");
        MoveMouse(new Point(300, 300));
        var watch = Stopwatch.StartNew();
        Press(zoomed ? ZoomKey : SpotlightKey);
        var v = SystemInformation.VirtualScreen;
        var bars = Taskbars();
        var before = BarState(bars);
        int flips = 0;
        int n = 0;
        foreach (var screen in Screen.AllScreens)
        {
            foreach (var cursor in Spots(screen.Bounds, 0.0, 0.5, 0.9))
            {
                MoveMouse(cursor);
                var at = Cursor.Position;
                int bright = 0, dark = 0, uneven;
                string where;
                using (var image = Capture())
                {
                    if (n++ == 4) Save(image, layout + (zoomed ? "-spotlight-zoomed" : "-spotlight"));
                    uneven = Unevenness(image, at, level, out where);
                    foreach (var other in Screen.AllScreens)
                        foreach (var spot in Spots(other.Bounds, 0.002, 0.2, 0.4, 0.6, 0.8, 0.9, 0.998))
                        {
                            var source = new Point((int)(at.X + (spot.X - at.X) / level), (int)(at.Y + (spot.Y - at.Y) / level));
                            if (!Screen.AllScreens.Any(s => Rectangle.Inflate(s.Bounds, -1, -60).Contains(source))) continue;
                            double distance = Math.Sqrt(Math.Pow(spot.X - at.X, 2) + Math.Pow(spot.Y - at.Y, 2));
                            int brightness = image.GetPixel(spot.X - v.X, spot.Y - v.Y).G;
                            if (distance > 250 && brightness > 100) bright++;
                            if (distance < 190 && brightness < 240) dark++;
                        }
                }
                Check("spotlight " + level + "x is even, cursor " + at.X + "," + at.Y, uneven <= 2, where);
                Check("spotlight, cursor " + at.X + "," + at.Y, bright == 0 && dark == 0, bright + " spots not dimmed, " + dark + " wrongly dimmed");
                // Small moves, watching whether the taskbars keep jumping in front and behind.
                for (int i = 0; i < 12; i++)
                {
                    mouse_event(1, 3, 1, 0, UIntPtr.Zero);
                    Pump(10);
                    var now = BarState(bars);
                    if (now != before) flips++;
                    before = now;
                }
            }
        }
        Check("taskbars stay put (" + bars.Count + ")", flips <= 1, flips + " changes");
        Press(zoomed ? ZoomKey : SpotlightKey);
        StopLupa(process);
    }

    // The mouse waits for Lupa while Lupa watches it. Windows returns from an injected mouse move only once
    // that's over, so the slowest one says how long the mouse was stuck.
    static double LongestStall(Action action)
    {
        double longest = 0;
        bool done = false;
        var mover = new Thread(() =>
        {
            for (int step = 1; !Volatile.Read(ref done); step = -step)
            {
                var watch = Stopwatch.StartNew();
                mouse_event(1, step, 0, 0, UIntPtr.Zero);
                longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds);
                Thread.Sleep(1);
            }
        });
        mover.Start();
        action();
        Volatile.Write(ref done, true);
        mover.Join();
        return longest;
    }

    // Other programs can hold up the mouse too, so it's the typical time that counts, not the worst.
    static void CheckStalls(bool zoomed, bool smooth)
    {
        const double Most = 15;
        var process = StartLupa("start_zoom = 2\nsmooth_zoom = " + (smooth ? "true" : "false") + "\n");
        var b = Screen.PrimaryScreen.Bounds;
        MoveMouse(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
        byte key = zoomed ? ZoomKey : SpotlightKey;
        List<double> on = new List<double>(), off = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            on.Add(LongestStall(() => Press(key)));
            off.Add(LongestStall(() => Press(key)));
        }
        process.Refresh();
        string name = (zoomed ? "zoom and spotlight" : "spotlight only") + (smooth ? ", smooth" : "");
        foreach (var times in new[] { on, off })
        {
            var sorted = times.OrderBy(t => t).ToList();
            string all = string.Join(" ", times.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
            Check("mouse keeps moving: " + name + (times == on ? " on" : " off"), sorted[sorted.Count / 2] < Most, "ms: " + all);
        }
        Console.WriteLine("        most memory used: " + process.PeakPagedMemorySize64 / 1048576 + " MB");
        StopLupa(process);
    }

    // How far the primary monitor is zoomed in, from how far apart two spots on it are.
    static double Level()
    {
        var r = Screen.PrimaryScreen.Bounds;
        Point a = new Point(r.X + r.Width / 10, r.Y + r.Height / 2), b = new Point(r.X + r.Width * 9 / 10, a.Y);
        var v = SystemInformation.VirtualScreen;
        using (var image = Capture())
        {
            var shown = PositionOf(image.GetPixel(b.X - v.X, b.Y - v.Y)).X - PositionOf(image.GetPixel(a.X - v.X, a.Y - v.Y)).X;
            return shown <= 0 ? 0 : (double)(b.X - a.X) / shown;
        }
    }

    static void CheckLevel(string name, double expected)
    {
        double level = Level();
        Check(name, Math.Abs(level / expected - 1) < 0.04, "zoom is " + level.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", expected " + expected.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
    }

    static void Tap(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        Pump(30);
        keybd_event(key, 0, 2, UIntPtr.Zero);
        Pump(300);
    }

    static void Hold(bool down, params byte[] keys)
    {
        foreach (byte k in down ? keys : keys.Reverse()) keybd_event(k, 0, down ? 0u : 2u, UIntPtr.Zero);
        Pump(400);
    }

    static void Wheel(int notches)
    {
        mouse_event(0x800, 0, 0, 120 * notches, UIntPtr.Zero);
        Pump(300);
    }

    static void SideButton(bool down)
    {
        mouse_event(down ? 0x80u : 0x100u, 0, 0, 2, UIntPtr.Zero);
        Pump(400);
    }

    // Everything that changes the zoom, on whatever monitors there are.
    static void CheckControls()
    {
        const byte PageUp = 0x21, PageDown = 0x22, Ctrl = 17, Alt = 18;
        ShowPads(false);
        var b = Screen.PrimaryScreen.Bounds;
        MoveMouse(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));

        var process = StartLupa("spotlight = false\nzoom_in_hotkey = PageUp\nzoom_out_hotkey = PageDown\nremember_zoom = true\n");
        Tap(PageUp);
        CheckLevel("zoom in does nothing before zooming", 1);
        Press(ZoomKey);
        CheckLevel("pressing the hotkey zooms", 2);
        Wheel(1);
        CheckLevel("wheel up", 2.5);
        Wheel(-2);
        CheckLevel("wheel down", 1.6);
        Tap(PageUp);
        CheckLevel("zoom in hotkey", 2);
        Tap(PageUp);
        Tap(PageUp);
        Tap(PageDown);
        CheckLevel("zoom out hotkey", 2.5);
        Press(ZoomKey);
        CheckLevel("pressing it again stops", 1);
        Press(ZoomKey);
        CheckLevel("the last zoom is remembered", 2.5);
        StopLupa(process);
        CheckLevel("closing while zoomed undoes it", 1);

        process = StartLupa("spotlight = false\nhold_to_zoom = true\nsmooth_zoom = true\nzoom_in_hotkey = PageUp\n");
        Hold(true, Ctrl, Alt, ZoomKey);
        CheckLevel("holding the hotkey zooms, smoothly", 2);
        Tap(PageUp);
        Pump(300);
        CheckLevel("zoom in hotkey while holding", 2.5);
        Hold(false, Ctrl, Alt, ZoomKey);
        Pump(300);
        CheckLevel("letting go stops", 1);
        StopLupa(process);

        process = StartLupa("spotlight = false\nzoom_hotkey = Mouse5\nhold_to_zoom = true\nscroll_to_zoom = false\n");
        SideButton(true);
        CheckLevel("holding a mouse button zooms", 2);
        Wheel(1);
        CheckLevel("the wheel is left alone if it's turned off", 2);
        SideButton(false);
        CheckLevel("letting go of it stops", 1);
        StopLupa(process);

        // With the hotkey taken by another program (this one), settings open so that it can be changed.
        bool ours = RegisterHotKey(IntPtr.Zero, 1, 3, ZoomKey);
        process = StartLupa("spotlight = false\n", "");
        Check("settings open if the hotkey is taken", ours && FindWindow(null, "Lupa settings") != IntPtr.Zero);
        PostMessage(FindWindow(null, "Lupa settings"), 0x10, IntPtr.Zero, IntPtr.Zero);
        UnregisterHotKey(IntPtr.Zero, 1);
        Pump(5500);
        Press(ZoomKey);
        CheckLevel("the hotkey works once it's free", 2);
        StopLupa(process);
    }

    static List<IntPtr> Taskbars()
    {
        var bars = new List<IntPtr>();
        var main = FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) bars.Add(main);
        for (var bar = IntPtr.Zero; (bar = FindWindowEx(IntPtr.Zero, bar, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) bars.Add(bar);
        return bars;
    }

    static string BarState(List<IntPtr> bars) { return string.Join(",", bars.Select(b => (GetWindowLong(b, -20) & 8) != 0 ? "top" : "normal")); }

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        lupa = Path.GetFullPath(args[0]);
        folder = Path.GetDirectoryName(lupa);
        var devices = Devices();
        var layouts = new Dictionary<string, Rectangle[]>
        {
            { "right", new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 0, 1920, 1080) } },
            { "left", new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(-1920, 0, 1920, 1080) } },
            { "above-smaller", new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(300, -768, 1024, 768) } },
            { "left-offset", new[] { new Rectangle(0, 0, 1024, 768), new Rectangle(-1920, -200, 1920, 1080) } },
            { "three", new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(-1024, 300, 1024, 768), new Rectangle(1920, -400, 1920, 1080) } },
        };
        // With "here" after the app's path, the monitors stay as they are, for trying it on a real PC.
        // "controls" does too, and only checks the hotkeys, the wheel and so on; "stalls" only the mouse.
        bool stalls = args.Length > 1 && args[1] == "stalls";
        bool controls = args.Length > 1 && args[1] == "controls";
        bool here = args.Length > 1 && args[1] == "here";
        if (here) layouts = new Dictionary<string, Rectangle[]> { { "here", null } };
        if (controls || stalls) layouts.Clear();
        if (stalls)
            foreach (bool zoomed in new[] { true, false })
                foreach (bool smooth in new[] { true, false }) CheckStalls(zoomed, smooth);
        else if (!here) CheckControls();
        foreach (var layout in layouts)
        {
            Console.WriteLine(layout.Key);
            if (!here && !Arrange(devices, layout.Value)) { Check("arranging the monitors", false); continue; }
            CheckZoom(layout.Key, 2);
            CheckZoom(layout.Key, 3.5);
            CheckSpotlight(layout.Key, 2);
            CheckSpotlight(layout.Key, 3.3);
            CheckSpotlight(layout.Key, 1);
            foreach (bool zoomed in new[] { true, false })
                foreach (bool smooth in new[] { true, false }) CheckStalls(zoomed, smooth);
        }
        Console.WriteLine(checks + " checks, " + failures + " failed");
        return failures > 0 ? 1 : 0;
    }
}
