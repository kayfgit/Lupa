using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Every setting, in two columns. Changes apply right away, so there's nothing to save or cancel.
class SettingsWindow : Form
{
    // Layout, in 96 DPI pixels.
    const int Margins = 28, ColumnGap = 44, ColumnWidth = 372, RowHeight = 36, HeadingHeight = 34, SectionGap = 22;
    const int FieldWidth = 176;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetDpiForSystem();

    // Set by the owner.
    public Action Changed = () => { };
    public Action<bool> PauseHotkeys = paused => { };
    public Func<Hotkey, bool> IsHotkeyFree = hotkey => true;
    public Func<bool> GetStartWithWindows = () => false;
    public Action<bool> SetStartWithWindows = enabled => { };
    // The largest the window may be. Replaced in tests.
    public Func<Size> AvailableSize;

    readonly Settings settings;
    Theme theme;
    float scale;
    // Copy every setting into its control. Also stops those updates from counting as changes.
    readonly List<Action> refreshers = new List<Action>();
    bool refreshing;
    Label hint;
    const string DefaultHint = "Click a hotkey to change it. Extra mouse buttons work too.";

    public SettingsWindow(Settings settings, Icon icon)
    {
        this.settings = settings;
        Icon = icon;
        Text = "Lupa settings";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AvailableSize = () => (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.FromPoint(Cursor.Position)).WorkingArea.Size;
        Build(GetDpiForSystem());
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBar();
        int dpi = GetDpiForWindow(Handle);
        if (dpi != (int)Math.Round(scale * 96)) Build(dpi);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Its size may have changed to fit the monitor's scaling after it was placed.
        CenterToScreen();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // "Start with Windows" can also be changed from the tray menu.
        RefreshControls();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        base.OnKeyDown(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_SETTINGCHANGE = 0x001A, WM_DPICHANGED = 0x02E0;
        base.WndProc(ref m);
        if (m.Msg == WM_DPICHANGED)
        {
            var suggested = Marshal.PtrToStructure<Rectangle>(m.LParam); // left, top, right, bottom
            Build(m.WParam.ToInt32() & 0xFFFF);
            Location = suggested.Location;
        }
        else if (m.Msg == WM_SETTINGCHANGE && Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet")
        {
            Build((int)Math.Round(scale * 96));
            ApplyTitleBar();
        }
    }

    void ApplyTitleBar()
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        int dark = theme.Dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    int S(double size) { return (int)Math.Round(size * scale); }

    void Build(int dpi)
    {
        scale = dpi / 96f;
        theme = new Theme();
        SuspendLayout();
        // Also undoes any scrolling, which would shift everything placed below.
        AutoScroll = false;
        refreshers.Clear();
        while (Controls.Count > 0) Controls[0].Dispose();

        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = new Font("Segoe UI", 13.5f * scale, GraphicsUnit.Pixel);

        int x = S(Margins), y = S(Margins - 6);
        Heading("Hotkeys", x, ref y);
        HotkeyRow("Zoom", x, ref y, false, true, () => settings.ZoomHotkey, v => settings.ZoomHotkey = v);
        ModeRow(x, ref y);
        HotkeyRow("Zoom in", x, ref y, true, false, () => settings.ZoomInHotkey, v => settings.ZoomInHotkey = v);
        HotkeyRow("Zoom out", x, ref y, true, false, () => settings.ZoomOutHotkey, v => settings.ZoomOutHotkey = v);
        HotkeyRow("Spotlight on or off", x, ref y, false, false, () => settings.SpotlightHotkey, v => settings.SpotlightHotkey = v);
        // Two lines, since messages about hotkeys that can't be used are longer.
        hint = new Label { Bounds = new Rectangle(x, y + S(4), S(ColumnWidth), S(40)), ForeColor = theme.Muted, UseMnemonic = false };
        hint.Text = DefaultHint;
        Controls.Add(hint);
        y += S(44);

        y += S(SectionGap);
        Heading("Lupa", x, ref y);
        SwitchRow("Start with Windows", x, ref y, () => GetStartWithWindows(), v => SetStartWithWindows(v), false);
        int leftBottom = y;

        x = S(Margins + ColumnWidth + ColumnGap);
        y = S(Margins - 6);
        Heading("Zoom", x, ref y);
        ZoomRow("Starting zoom", x, ref y, Settings.LowestZoom, Settings.HighestZoom, () => settings.StartZoom, v => settings.StartZoom = v);
        SwitchRow("Remember the last zoom", x, ref y, () => settings.RememberZoom, v => settings.RememberZoom = v, true);
        ZoomRow("Smallest zoom", x, ref y, Settings.LowestZoom, 10, () => settings.MinZoom, v => settings.MinZoom = v);
        ZoomRow("Largest zoom", x, ref y, 2, Settings.HighestZoom, () => settings.MaxZoom, v => settings.MaxZoom = v);
        SwitchRow("Scroll to change the zoom", x, ref y, () => settings.ScrollToZoom, v => settings.ScrollToZoom = v, true);
        SliderRow("Zoom per scroll step", x, ref y, 5, 100, 5, v => v + "%", () => settings.ScrollStep, v => settings.ScrollStep = v);
        SwitchRow("Smooth zoom", x, ref y, () => settings.SmoothZoom, v => settings.SmoothZoom = v, true);
        SwitchRow("Show the mouse cursor", x, ref y, () => settings.ShowCursor, v => settings.ShowCursor = v, true);

        y += S(SectionGap);
        Heading("Spotlight", x, ref y);
        SwitchRow("Dim the screen around the cursor", x, ref y, () => settings.Spotlight, v => settings.Spotlight = v, true);
        SliderRow("Circle radius", x, ref y, 50, 600, 10, v => v + " px", () => settings.SpotlightRadius, v => settings.SpotlightRadius = v);
        SliderRow("Soft edge", x, ref y, 0, 200, 5, v => v + " px", () => settings.SpotlightEdge, v => settings.SpotlightEdge = v);
        SliderRow("Darkness", x, ref y, 10, 100, 1, v => v + "%", () => settings.SpotlightDarkness, v => settings.SpotlightDarkness = v);

        int bottom = Math.Max(leftBottom, y);
        var reset = new FlatButton(theme, scale) { Text = "Reset to defaults" };
        reset.Bounds = new Rectangle(S(Margins) - S(Ring.Width), bottom - S(RowHeight), S(150), S(RowHeight));
        reset.Click += (s, e) => Reset();
        Controls.Add(reset);

        FitTo(new Size(S(2 * Margins + 2 * ColumnWidth + ColumnGap), bottom + S(Margins - 6)));
        RefreshControls();
        ResumeLayout();
    }

    // Makes the window big enough for its content, or as big as the screen allows with scroll bars for the rest.
    void FitTo(Size content)
    {
        var border = SizeFromClientSize(Size.Empty);
        var available = AvailableSize() - border;
        var size = content;
        if (content.Height > available.Height) size.Width += SystemInformation.VerticalScrollBarWidth;
        if (size.Width > available.Width) size.Height += SystemInformation.HorizontalScrollBarHeight;
        AutoScrollMinSize = content;
        // Setting the minimum size turns scrolling on, even when everything fits.
        AutoScroll = content.Height > available.Height || content.Width > available.Width;
        ClientSize = new Size(Math.Min(size.Width, available.Width), Math.Min(size.Height, available.Height));
    }

    void RefreshControls()
    {
        refreshing = true;
        foreach (var refresh in refreshers) refresh();
        refreshing = false;
    }

    void Apply()
    {
        Changed();
        // One setting can move another, such as a limit pushing the starting zoom.
        RefreshControls();
    }

    void Reset()
    {
        var defaults = new Settings();
        settings.CopyFrom(defaults);
        ShowHint(DefaultHint, false);
        Apply();
    }

    void Heading(string text, int x, ref int y)
    {
        var heading = new Label { Text = text, ForeColor = theme.Accent, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        heading.Font = new Font("Segoe UI Semibold", 15 * scale, GraphicsUnit.Pixel);
        heading.Bounds = new Rectangle(x, y, S(ColumnWidth), S(HeadingHeight));
        Controls.Add(heading);
        y += S(HeadingHeight);
    }

    // Adds a label with a control at the right edge of the column.
    void Row(string text, Control control, int width, int x, ref int y)
    {
        var label = new Label { Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        label.Bounds = new Rectangle(x, y, S(ColumnWidth) - width, S(RowHeight));
        control.AccessibleName = text;
        int height = control is Switch ? control.Height : S(RowHeight);
        control.Bounds = new Rectangle(x + S(ColumnWidth) - width + S(Ring.Width), y + (S(RowHeight) - height) / 2, width, height);
        Controls.Add(label);
        Controls.Add(control);
        y += S(RowHeight);
    }

    void SwitchRow(string text, int x, ref int y, Func<bool> get, Action<bool> set, bool isSetting)
    {
        var control = new Switch(theme, scale);
        Row(text, control, control.Width, x, ref y);
        refreshers.Add(() => control.Checked = get());
        control.CheckedChanged += (s, e) =>
        {
            if (refreshing) return;
            set(control.Checked);
            if (isSetting) Apply();
        };
    }

    void ZoomRow(string text, int x, ref int y, double min, double max, Func<double> get, Action<double> set)
    {
        SliderRow(text, x, ref y, min, max, 0.25, v => v.ToString("0.##", CultureInfo.CurrentCulture) + "x", get, set).Multiplying = true;
    }

    Slider SliderRow(string text, int x, ref int y, double min, double max, double step, Func<double, string> format, Func<double> get, Action<double> set)
    {
        var control = new Slider(theme, scale) { Minimum = min, Maximum = max, Step = step, Format = format };
        Row(text, control, S(FieldWidth), x, ref y);
        refreshers.Add(() => control.Value = get());
        control.Moved = v => { set(v); Apply(); };
        return control;
    }

    void ModeRow(int x, ref int y)
    {
        // A panel, so these two are one group for the arrow keys and for screen readers.
        var group = new Panel { BackColor = theme.Back };
        Row("How it works", group, S(FieldWidth), x, ref y);
        int half = group.Width / 2;
        var toggle = new Choice(theme, scale) { Text = "Press", AccessibleName = "Press to switch zoom on and off", Bounds = new Rectangle(0, 0, half, group.Height) };
        var hold = new Choice(theme, scale) { Text = "Hold", AccessibleName = "Zoom only while holding", Bounds = new Rectangle(half, 0, group.Width - half, group.Height) };
        group.Controls.Add(toggle);
        group.Controls.Add(hold);
        refreshers.Add(() => { toggle.Checked = !settings.HoldToZoom; hold.Checked = settings.HoldToZoom; });
        hold.CheckedChanged += (s, e) =>
        {
            if (refreshing) return;
            settings.HoldToZoom = hold.Checked;
            Apply();
            ShowHint(hold.Checked ? "Zoom stays on only while you hold the hotkey." : "Press the hotkey to zoom, and again to stop.", false);
        };
    }

    void HotkeyRow(string text, int x, ref int y, bool onlyWhileZoomed, bool required, Func<Hotkey> get, Action<Hotkey> set)
    {
        var box = new HotkeyBox(theme, scale);
        Row(text, box, S(FieldWidth), x, ref y);
        refreshers.Add(() => { box.Hotkey = get(); box.AccessibleName = text + " hotkey: " + get().DisplayText; });
        bool answered = false;
        box.RecordingStarted = () =>
        {
            answered = false;
            PauseHotkeys(true);
            ShowHint("Press the new hotkey. Esc cancels" + (get().IsSet && !required ? ", Backspace removes it" : "") + ". If nothing happens, another app is using it.", false);
        };
        box.RecordingEnded = () =>
        {
            PauseHotkeys(false);
            if (!answered) ShowHint(DefaultHint, false);
        };
        box.Recorded = hotkey =>
        {
            answered = true;
            string problem = ProblemWith(hotkey, onlyWhileZoomed, required, get);
            if (problem != null)
            {
                ShowHint(problem, true);
                return;
            }
            set(hotkey);
            Apply();
            ShowHint(hotkey.IsSet ? text + " is now " + hotkey.DisplayText + "." : text + " has no hotkey now.", false);
        };
    }

    // Why this hotkey can't be used for the row whose current hotkey is get(), or null if it can.
    string ProblemWith(Hotkey hotkey, bool onlyWhileZoomed, bool required, Func<Hotkey> get)
    {
        if (!hotkey.IsSet) return required ? "Lupa needs a hotkey for zooming." : null;
        if (hotkey.Equals(get())) return null;
        string problem = hotkey.Problem(onlyWhileZoomed);
        if (problem != null) return problem;
        foreach (var other in new[] { settings.ZoomHotkey, settings.ZoomInHotkey, settings.ZoomOutHotkey, settings.SpotlightHotkey })
            if (hotkey.Equals(other)) return "Lupa already uses " + hotkey.DisplayText + " for something else.";
        return IsHotkeyFree(hotkey) ? null : hotkey.DisplayText + " is used by another app or by Windows. Try a different one.";
    }

    public void ShowZoomHotkeyTaken()
    {
        ShowHint(settings.ZoomHotkey.DisplayText + " is used by another app, so it doesn't zoom. Click it to choose a different one.", true);
    }

    void ShowHint(string text, bool isProblem)
    {
        hint.Text = text;
        hint.ForeColor = isProblem ? theme.Danger : theme.Muted;
        hint.AccessibleRole = isProblem ? AccessibleRole.Alert : AccessibleRole.StaticText;
    }
}
