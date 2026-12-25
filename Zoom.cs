using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Lupa")]
[assembly: AssemblyProduct("Lupa")]
[assembly: AssemblyDescription("Zoom in around your cursor with a hotkey")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

static class Program
{
    const string AppName = "Lupa";
    // The installer (installer\Lupa.iss) uses these two names to find and close a running copy.
    const string MutexName = "Lupa-SingleInstance";
    const string MessageWindowTitle = "LupaMessageWindow";
    // Passed by the sign-in startup entry, so Lupa starts quietly.
    const string StartupArg = "--startup";
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Hotkey ids. Registrations made for hold mode (see RegisterHotkeys) add HeldOffset.
    const int ZoomId = 1, SpotlightId = 2, ZoomInId = 3, ZoomOutId = 4;
    const int HeldOffset = 10;

    const uint MOD_NOREPEAT = 0x4000;
    const int WM_CLOSE = 0x0010;
    const int WM_HOTKEY = 0x0312;
    const int WM_MOUSEMOVE = 0x0200;
    const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
    const int WM_MOUSEWHEEL = 0x020A;
    const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
    const int WM_APP_UPDATE = 0x8001;
    // Sent by a second copy of Lupa before it exits.
    const int WM_APP_SHOW_SETTINGS = 0x8002;
    // A mouse button that's a hotkey went down (lParam 1) or up (0); wParam is the hotkey id.
    const int WM_APP_MOUSE_HOTKEY = 0x8003;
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
    [DllImport("Magnification.dll")] static extern bool MagShowSystemCursor(bool show);

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

    static Settings settings;
    static string settingsPath;

    // Whether zoom mode is on. The view can still be moving back to 1x for a moment after it's off.
    static bool zoomed;
    // The spotlight has its own state while zoomed, so zooming in and out doesn't lose a spotlight
    // that was switched on by itself.
    static bool spotlightWhileZoomed, spotlightAlone;
    static readonly Motion motion = new Motion();
    static bool cursorHidden;

    // Animation frames: a background thread asks for one per screen refresh while this is true.
    static volatile bool animating;
    static readonly AutoResetEvent animationStarted = new AutoResetEvent(false);
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static double lastFrame;
    static int updatePending;

    // Where the cursor was when the view was last updated.
    static POINT followed;
    // Windows reports a mouse move just before the cursor gets there, so the view would stop one step
    // short. This keeps checking until the cursor has been still for a few ticks; the first tick can come
    // before the cursor has moved.
    static System.Windows.Forms.Timer catchUpTimer;
    const int StillTicksToStop = 5;
    static int stillTicks;

    static IntPtr mouseHook;
    // Held in a field so the delegate isn't garbage collected while the hook is installed.
    static readonly LowLevelMouseProc mouseProc = MouseHookProc;
    // Mouse button whose press was used as a hotkey, so its release is hidden from other apps too.
    static Keys swallowedButton;

    static readonly Dictionary<int, Hotkey> registered = new Dictionary<int, Hotkey>();
    // Set while the settings window is waiting for a new hotkey, so pressing the current one doesn't zoom.
    static bool hotkeysPaused;
    // Checks whether the hotkey is still down in hold mode.
    static System.Windows.Forms.Timer holdTimer;
    // Tries again to get a zoom hotkey that another app has.
    static System.Windows.Forms.Timer retryTimer;
    static System.Windows.Forms.Timer saveTimer;
    static readonly object saveLock = new object();
    // Settings text waiting to be written, or null.
    static string unsavedText;

    static MessageWindow window;
    static Spotlight spotlight;
    static NotifyIcon tray;
    static SettingsWindow settingsWindow;

    class MessageWindow : NativeWindow
    {
        public MessageWindow() { CreateHandle(new CreateParams { Caption = MessageWindowTitle }); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                HotkeyPressed(m.WParam.ToInt32() % HeldOffset);
            }
            else if (m.Msg == WM_APP_MOUSE_HOTKEY)
            {
                if (m.LParam != IntPtr.Zero) HotkeyPressed(m.WParam.ToInt32());
                else if (m.WParam.ToInt32() == ZoomId && settings.HoldToZoom) StopZoom();
            }
            else if (m.Msg == WM_APP_UPDATE)
            {
                Interlocked.Exchange(ref updatePending, 0);
                NextFrame();
            }
            else if (m.Msg == WM_APP_SHOW_SETTINGS)
            {
                ShowSettings();
            }
            else if (m.Msg == WM_CLOSE)
            {
                // Sent by the installer and uninstaller; exit through the normal path so zoom is undone.
                Application.Exit();
                return;
            }
            base.WndProc(ref m);
        }
    }

    static void HotkeyPressed(int id)
    {
        if (hotkeysPaused) return;
        switch (id)
        {
            case ZoomId:
                if (settings.HoldToZoom)
                {
                    StartZoom();
                    // Mouse buttons report their own release through the hook.
                    if (!settings.ZoomHotkey.IsMouse) holdTimer.Start();
                }
                else if (zoomed) StopZoom();
                else StartZoom();
                break;
            case SpotlightId:
                if (zoomed) spotlightWhileZoomed = !spotlightWhileZoomed;
                else spotlightAlone = !spotlightAlone;
                Animate();
                break;
            case ZoomInId: ChangeZoom(1); break;
            case ZoomOutId: ChangeZoom(-1); break;
        }
    }

    static void StartZoom()
    {
        if (zoomed) return;
        zoomed = true;
        motion.TargetLevel = settings.InitialZoom();
        spotlightWhileZoomed = settings.Spotlight || spotlightAlone;
        RegisterHotkeys();
        Animate();
    }

    static void StopZoom()
    {
        holdTimer.Stop();
        if (!zoomed) return;
        zoomed = false;
        if (settings.LastZoom != motion.TargetLevel)
        {
            settings.LastZoom = motion.TargetLevel;
            SaveSoon();
        }
        motion.TargetLevel = 1;
        RegisterHotkeys();
        Animate();
    }

    // Zooming all the way out stays in zoom mode (the spotlight and wheel stay on) until the hotkey.
    static void ChangeZoom(double notches)
    {
        if (!zoomed) return;
        motion.TargetLevel = settings.ClampZoom(motion.TargetLevel * Math.Pow(settings.StepFactor, notches));
        Animate();
    }

    // Starts moving towards the current targets, or jumps there if animations are off.
    static void Animate()
    {
        motion.TargetOpacity = (zoomed ? spotlightWhileZoomed : spotlightAlone) ? 1 : 0;
        HideCursor(zoomed && !settings.ShowCursor);
        UpdateMouseHook();
        if (!settings.SmoothZoom) motion.Finish();
        if (motion.Moving && !animating)
        {
            lastFrame = clock.Elapsed.TotalSeconds;
            animating = true;
            animationStarted.Set();
        }
        RequestUpdate();
    }

    // Hides the cursor everywhere, not just over Lupa's own windows.
    static void HideCursor(bool hide)
    {
        if (hide != cursorHidden && MagShowSystemCursor(!hide)) cursorHidden = hide;
    }

    static void AnimationThread()
    {
        while (true)
        {
            if (!animating) animationStarted.WaitOne();
            // Returns at the next screen refresh, or fails right away if composition is unavailable.
            if (DwmFlush() < 0) Thread.Sleep(8);
            RequestUpdate();
        }
    }

    static void NextFrame()
    {
        if (animating)
        {
            double now = clock.Elapsed.TotalSeconds;
            // After a hiccup, continue the animation instead of skipping most of it.
            motion.Step(Math.Min(now - lastFrame, 0.05));
            lastFrame = now;
        }
        if (!motion.Moving) animating = false;
        UpdateView();
    }

    // Windows shows desktop position (screen position / level + offset), both counted from the main
    // monitor's top-left corner, wherever the other monitors are. This offset keeps the cursor on screen
    // where it would be unzoomed, with everything around it magnified away from it.
    internal static int ViewOffset(int cursor, double level)
    {
        return (int)Math.Round(cursor * (1 - 1 / level));
    }

    // Pans the magnified view so it follows the cursor, then moves the spotlight onto it.
    static void UpdateView()
    {
        POINT p;
        GetCursorPos(out p);
        followed = p;
        stillTicks = 0;
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN), vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        double level = motion.Level;

        // Hide the spotlight before unzooming so it never shows at the wrong size.
        if (motion.Opacity == 0) spotlight.Hide();

        if (level == 1)
        {
            MagSetFullscreenTransform(1.0f, 0, 0);
        }
        else
        {
            MagSetFullscreenTransform((float)level, ViewOffset(p.X, level), ViewOffset(p.Y, level));
        }

        if (motion.Opacity > 0)
            spotlight.Show(p.X, p.Y, level, motion.TargetLevel, motion.Opacity, motion.Moving, new Rectangle(vx, vy, vw, vh));
        catchUpTimer.Enabled = level != 1 || motion.Opacity > 0;
        UpdateMouseHook();
    }

    static void CatchUp()
    {
        POINT p;
        GetCursorPos(out p);
        if (p.X != followed.X || p.Y != followed.Y) UpdateView();
        else if (++stillTicks >= StillTicksToStop) catchUpTimer.Stop();
    }

    // Undoes everything at once, for closing Lupa.
    static void ResetView()
    {
        HideCursor(false);
        spotlight.Hide();
        MagSetFullscreenTransform(1.0f, 0, 0);
        if (mouseHook != IntPtr.Zero) UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
    }

    // Mouse events can arrive far faster than the screen refreshes, so collapse them into
    // one pending update that runs after the hook returns.
    static void RequestUpdate()
    {
        if (Interlocked.Exchange(ref updatePending, 1) == 1) return;
        PostMessage(window.Handle, WM_APP_UPDATE, IntPtr.Zero, IntPtr.Zero);
    }

    // The mouse is only watched when there's something to do with it: following the cursor, or
    // waiting for a mouse button that's a hotkey.
    static void UpdateMouseHook()
    {
        bool showing = zoomed || motion.Moving || motion.Level != 1 || motion.Opacity > 0;
        bool needed = showing || settings.ZoomHotkey.IsMouse || settings.SpotlightHotkey.IsMouse;
        if (needed && mouseHook == IntPtr.Zero)
        {
            mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, GetModuleHandle(null), 0);
        }
        else if (!needed && mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }
    }

    static IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == WM_MOUSEMOVE)
            {
                if (motion.Level != 1 || motion.Opacity > 0) RequestUpdate();
            }
            else if (msg == WM_MOUSEWHEEL)
            {
                if (zoomed && settings.ScrollToZoom)
                {
                    // One wheel notch is 120 units; touchpads send smaller steps.
                    ChangeZoom((short)(MouseData(lParam) >> 16) / 120.0);
                    // Swallow the scroll so the window under the cursor doesn't also scroll.
                    return (IntPtr)1;
                }
            }
            else if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP || msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP)
            {
                Keys button = msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP ? Keys.MButton
                    : (MouseData(lParam) >> 16) == 1 ? Keys.XButton1 : Keys.XButton2;
                if (MouseButton(button, msg == WM_XBUTTONDOWN || msg == WM_MBUTTONDOWN)) return (IntPtr)1;
            }
        }
        return CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    static uint MouseData(IntPtr hookInfo)
    {
        return Marshal.PtrToStructure<MSLLHOOKSTRUCT>(hookInfo).mouseData;
    }

    // Returns true if the button is a hotkey and other apps shouldn't see it.
    static bool MouseButton(Keys button, bool down)
    {
        if (!down)
        {
            if (button != swallowedButton) return false;
            swallowedButton = Keys.None;
            // Only the zoom hotkey cares about being released, and only in hold mode.
            if (settings.ZoomHotkey.Key == button) PostMessage(window.Handle, WM_APP_MOUSE_HOTKEY, (IntPtr)ZoomId, IntPtr.Zero);
            return true;
        }

        if (hotkeysPaused) return false;
        var pressed = new Hotkey(HeldModifiers(), button);
        foreach (var binding in Bindings())
        {
            if (!binding.Value.Equals(pressed)) continue;
            swallowedButton = button;
            PostMessage(window.Handle, WM_APP_MOUSE_HOTKEY, (IntPtr)binding.Key, (IntPtr)1);
            return true;
        }
        return false;
    }

    static bool IsDown(Keys key) { return GetAsyncKeyState((int)key) < 0; }

    static Modifiers HeldModifiers()
    {
        return (IsDown(Keys.Menu) ? Modifiers.Alt : 0)
            | (IsDown(Keys.ControlKey) ? Modifiers.Ctrl : 0)
            | (IsDown(Keys.ShiftKey) ? Modifiers.Shift : 0)
            | (IsDown(Keys.LWin) || IsDown(Keys.RWin) ? Modifiers.Win : 0);
    }

    // The hotkeys that should work right now, by id.
    static IEnumerable<KeyValuePair<int, Hotkey>> Bindings()
    {
        yield return new KeyValuePair<int, Hotkey>(ZoomId, settings.ZoomHotkey);
        yield return new KeyValuePair<int, Hotkey>(SpotlightId, settings.SpotlightHotkey);
        if (!zoomed) yield break;
        yield return new KeyValuePair<int, Hotkey>(ZoomInId, settings.ZoomInHotkey);
        yield return new KeyValuePair<int, Hotkey>(ZoomOutId, settings.ZoomOutHotkey);
        // While the zoom hotkey is held its modifiers are down too: with Alt+Q held, Page Up is Alt+Page Up.
        if (!settings.HoldToZoom || settings.ZoomHotkey.Modifiers == Modifiers.None) yield break;
        var held = settings.ZoomHotkey.Modifiers;
        yield return new KeyValuePair<int, Hotkey>(ZoomInId + HeldOffset, new Hotkey(settings.ZoomInHotkey.Modifiers | held, settings.ZoomInHotkey.Key));
        yield return new KeyValuePair<int, Hotkey>(ZoomOutId + HeldOffset, new Hotkey(settings.ZoomOutHotkey.Modifiers | held, settings.ZoomOutHotkey.Key));
    }

    // Makes Windows send us exactly the hotkeys in Bindings(). Mouse buttons go through the hook instead.
    // Returns false if another app has the zoom hotkey.
    static bool RegisterHotkeys()
    {
        var wanted = new Dictionary<int, Hotkey>();
        if (!hotkeysPaused)
        {
            foreach (var binding in Bindings())
                if (binding.Value.IsSet && !binding.Value.IsMouse) wanted[binding.Key] = binding.Value;
        }

        // Leave unchanged ones alone: this also runs while the zoom hotkey is still being pressed.
        foreach (int id in new List<int>(registered.Keys))
        {
            Hotkey hotkey;
            if (wanted.TryGetValue(id, out hotkey) && hotkey.Equals(registered[id])) continue;
            UnregisterHotKey(window.Handle, id);
            registered.Remove(id);
        }
        foreach (var binding in wanted)
        {
            if (registered.ContainsKey(binding.Key)) continue;
            // Holding a zoom in/out key keeps zooming; the others act once per press.
            uint repeat = binding.Key % HeldOffset >= ZoomInId ? 0 : MOD_NOREPEAT;
            if (RegisterHotKey(window.Handle, binding.Key, (uint)binding.Value.Modifiers | repeat, (uint)binding.Value.Key))
                registered.Add(binding.Key, binding.Value);
        }

        bool ok = hotkeysPaused || settings.ZoomHotkey.IsMouse || registered.ContainsKey(ZoomId);
        retryTimer.Enabled = !ok;
        return ok;
    }

    // Used by the settings window before it switches to a new hotkey.
    static bool IsHotkeyFree(Hotkey hotkey)
    {
        const int testId = 99;
        if (hotkey.IsMouse || !hotkey.IsSet) return true;
        if (!RegisterHotKey(window.Handle, testId, (uint)hotkey.Modifiers | MOD_NOREPEAT, (uint)hotkey.Key)) return false;
        UnregisterHotKey(window.Handle, testId);
        return true;
    }

    static void PauseHotkeys(bool paused)
    {
        hotkeysPaused = paused;
        RegisterHotkeys();
    }

    static void HoldTick()
    {
        var hotkey = settings.ZoomHotkey;
        if (!IsDown(hotkey.Key) || (HeldModifiers() & hotkey.Modifiers) != hotkey.Modifiers) StopZoom();
    }

    // Puts changed settings into effect, including on a zoom that's on right now.
    static void SettingsChanged()
    {
        settings.Normalize();
        spotlight.SetLook(settings.SpotlightRadius, settings.SpotlightEdge, settings.SpotlightDarkness);
        if (zoomed)
        {
            motion.TargetLevel = settings.ClampZoom(motion.TargetLevel);
            spotlightWhileZoomed = settings.Spotlight || spotlightAlone;
        }
        RegisterHotkeys();
        UpdateTrayText();
        Animate();
        SaveSoon();
    }

    // Dragging a slider changes a setting many times a second; write the file once it stops.
    static void SaveSoon()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    // Writes in the background: a virus scanner can hold a file up for over a second, and until this
    // thread is back the mouse would be stuck too (see MouseHookProc).
    static void SaveInBackground()
    {
        saveTimer.Stop();
        Interlocked.Exchange(ref unsavedText, settings.Serialize());
        ThreadPool.QueueUserWorkItem(state => WriteUnsaved());
    }

    static void WriteUnsaved()
    {
        lock (saveLock)
        {
            string text = Interlocked.Exchange(ref unsavedText, null);
            if (text != null) Settings.Write(settingsPath, text);
        }
    }

    // For closing Lupa: returns once everything is written.
    static void FinishSaving()
    {
        if (saveTimer.Enabled) Interlocked.Exchange(ref unsavedText, settings.Serialize());
        WriteUnsaved();
    }

    static void ShowSettings()
    {
        if (settingsWindow == null)
        {
            settingsWindow = new SettingsWindow(settings, LoadIcon(SystemInformation.IconSize))
            {
                Changed = SettingsChanged,
                PauseHotkeys = PauseHotkeys,
                IsHotkeyFree = IsHotkeyFree,
                GetStartWithWindows = StartsWithWindows,
                SetStartWithWindows = SetStartWithWindows,
            };
            settingsWindow.FormClosed += (s, e) => settingsWindow = null;
            settingsWindow.Show();
        }
        if (settingsWindow.WindowState == FormWindowState.Minimized) settingsWindow.WindowState = FormWindowState.Normal;
        settingsWindow.Activate();
        if (retryTimer.Enabled) settingsWindow.ShowZoomHotkeyTaken();
    }

    static string HowToZoom()
    {
        return (settings.HoldToZoom ? "Hold " : "Press ") + settings.ZoomHotkey.DisplayText + " to zoom";
    }

    static void UpdateTrayText() { tray.Text = AppName + " (" + HowToZoom() + ")"; }

    static bool StartsWithWindows()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
            return key != null && key.GetValue(AppName) != null;
    }

    static void SetStartWithWindows(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
        {
            if (enabled) key.SetValue(AppName, "\"" + Application.ExecutablePath + "\" " + StartupArg);
            else key.DeleteValue(AppName, false);
        }
    }

    static Icon LoadIcon(Size iconSize)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Lupa.ico"))
            return new Icon(stream, iconSize);
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Per-monitor DPI aware (v2) so cursor coordinates are real pixels.
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        bool quietStart = Array.IndexOf(args, StartupArg) >= 0;

        bool firstInstance;
        using (new Mutex(true, MutexName, out firstInstance))
        {
            if (!firstInstance)
            {
                // Opening Lupa again is a way to get to its settings.
                if (!quietStart)
                {
                    const int anyProcess = -1;
                    AllowSetForegroundWindow(anyProcess);
                    PostMessage(FindWindow(null, MessageWindowTitle), WM_APP_SHOW_SETTINGS, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }
            Run(quietStart);
        }
    }

    static void Run(bool quietStart)
    {
        if (!MagInitialize())
        {
            MessageBox.Show("Failed to initialize the Windows Magnification API.", AppName);
            return;
        }

        settingsPath = Settings.FindPath(Path.GetDirectoryName(Application.ExecutablePath));
        settings = Settings.Load(settingsPath);

        holdTimer = new System.Windows.Forms.Timer { Interval = 15 };
        holdTimer.Tick += (s, e) => HoldTick();
        catchUpTimer = new System.Windows.Forms.Timer { Interval = 15 };
        catchUpTimer.Tick += (s, e) => CatchUp();
        saveTimer = new System.Windows.Forms.Timer { Interval = 500 };
        saveTimer.Tick += (s, e) => SaveInBackground();
        retryTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        retryTimer.Tick += (s, e) => RegisterHotkeys();

        window = new MessageWindow();
        spotlight = new Spotlight();
        spotlight.SetLook(settings.SpotlightRadius, settings.SpotlightEdge, settings.SpotlightDarkness);
        new Thread(AnimationThread) { IsBackground = true, Name = "Animation" }.Start();

        var openSettings = new MenuItem("Settings...", (s, e) => ShowSettings()) { DefaultItem = true };
        var startWithWindows = new MenuItem("Start with Windows", (s, e) => SetStartWithWindows(!StartsWithWindows()));
        var menu = new ContextMenu(new[] { openSettings, startWithWindows, new MenuItem("-"), new MenuItem("Exit", (s, e) => Application.Exit()) });
        menu.Popup += (s, e) => startWithWindows.Checked = StartsWithWindows();

        tray = new NotifyIcon { Icon = LoadIcon(SystemInformation.SmallIconSize), ContextMenu = menu, Visible = true };
        UpdateTrayText();
        tray.DoubleClick += (s, e) => ShowSettings();
        tray.BalloonTipClicked += (s, e) => ShowSettings();

        // Windows loads its magnifier the first time a thread really zooms, which takes about half a
        // second. Get that over with now, with a zoom too small to see, so the first real one is instant.
        MagSetFullscreenTransform(1.0001f, 0, 0);
        MagSetFullscreenTransform(1.0f, 0, 0);

        bool hotkeyWorks = RegisterHotkeys();
        UpdateMouseHook();
        if (!hotkeyWorks && !quietStart)
        {
            ShowSettings();
        }
        else if (!hotkeyWorks)
        {
            tray.ShowBalloonTip(10000, settings.ZoomHotkey.DisplayText + " is used by another app", "Click here to choose a different hotkey for " + AppName + ".", ToolTipIcon.Warning);
        }
        else if (!quietStart)
        {
            tray.ShowBalloonTip(5000, AppName + " is running", HowToZoom() + " in around your cursor. Click here to change the hotkey and other settings.", ToolTipIcon.None);
        }

        Application.Run();

        StopZoom();
        ResetView();
        FinishSaving();
        foreach (int id in registered.Keys) UnregisterHotKey(window.Handle, id);
        MagUninitialize();
        tray.Visible = false;
        spotlight.Destroy();
        window.DestroyHandle();
    }
}
