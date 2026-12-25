using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using Microsoft.Win32;

// Colors for the settings window: Windows' light or dark app theme, or its high contrast colors.
class Theme
{
    // For taking pictures of the window in either theme (see docs\screenshots.ps1).
    public static bool? DarkOverride = null;

    public readonly bool Dark;
    public readonly Color Back, Field, FieldHover, Line, Text, Muted, Accent, OnAccent, Danger;

    public Theme()
    {
        if (SystemInformation.HighContrast)
        {
            Back = Field = SystemColors.Window;
            FieldHover = SystemColors.Window;
            Line = Text = Muted = Danger = SystemColors.WindowText;
            Accent = SystemColors.Highlight;
            OnAccent = SystemColors.HighlightText;
            Dark = Back.GetBrightness() < 0.5;
            return;
        }

        object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        Dark = DarkOverride ?? (light is int && (int)light == 0);
        Back = Dark ? Rgb(0x15171C) : Rgb(0xFAFBFC);
        Field = Dark ? Rgb(0x23262E) : Rgb(0xEBEEF2);
        FieldHover = Dark ? Rgb(0x2D313B) : Rgb(0xDFE4EA);
        Line = Dark ? Rgb(0x7C8494) : Rgb(0x7A8494);
        Text = Dark ? Rgb(0xE9EDF3) : Rgb(0x15171C);
        Muted = Dark ? Rgb(0x9CA5B4) : Rgb(0x59616E);
        Accent = Dark ? Rgb(0x8FD3F4) : Rgb(0x0F6A94);
        OnAccent = Dark ? Rgb(0x15171C) : Color.White;
        Danger = Dark ? Rgb(0xFF9B8E) : Rgb(0xB3261E);
    }

    static Color Rgb(int value) { return Color.FromArgb(255, Color.FromArgb(value)); }
}

// Drawing shared by the controls below. Sizes are in 96 DPI pixels and scaled when used.
static class Draw
{
    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(Graphics g, Color color, RectangleF r, float radius)
    {
        using (var path = RoundedRect(r, radius))
        using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
    }

    public static void Outline(Graphics g, Color color, float width, RectangleF r, float radius)
    {
        r.Inflate(-width / 2, -width / 2);
        using (var path = RoundedRect(r, radius))
        using (var pen = new Pen(color, width)) g.DrawPath(pen, path);
    }

    // Starts painting a control: clears it and draws the keyboard focus ring around it.
    public static void Begin(Graphics g, Control control, Theme theme, float scale, bool focusRing)
    {
        g.Clear(theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (focusRing) Outline(g, theme.Accent, 2 * scale, control.ClientRectangle, 8 * scale);
    }
}

// Space kept free around every control for its focus ring, so layouts need to allow for it.
static class Ring { public const int Width = 3; }

// An on/off switch. Being a CheckBox gives it keyboard and screen reader support.
class Switch : CheckBox
{
    readonly Theme theme;
    readonly float scale;

    public Switch(Theme theme, float scale)
    {
        this.theme = theme;
        this.scale = scale;
        AutoSize = false;
        Size = new Size((int)(46 * scale), (int)(28 * scale));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Begin(g, this, theme, scale, Focused && ShowFocusCues);
        float inset = (Ring.Width + 1) * scale;
        var track = new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset);
        float knob = track.Height - 8 * scale;
        float y = track.Y + 4 * scale;
        if (Checked)
        {
            Draw.Fill(g, theme.Accent, track, track.Height / 2);
            using (var brush = new SolidBrush(theme.OnAccent)) g.FillEllipse(brush, track.Right - 4 * scale - knob, y, knob, knob);
        }
        else
        {
            Draw.Outline(g, theme.Line, 1.5f * scale, track, track.Height / 2);
            using (var brush = new SolidBrush(theme.Line)) g.FillEllipse(brush, track.X + 4 * scale, y, knob, knob);
        }
    }
}

// One option of a small group shown side by side.
class Choice : RadioButton
{
    readonly Theme theme;
    readonly float scale;

    public Choice(Theme theme, float scale)
    {
        this.theme = theme;
        this.scale = scale;
        AutoSize = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Begin(g, this, theme, scale, Focused && ShowFocusCues);
        var body = RectangleF.Inflate(ClientRectangle, -Ring.Width * scale, -Ring.Width * scale);
        Draw.Fill(g, Checked ? theme.Accent : theme.Field, body, 6 * scale);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Checked ? theme.OnAccent : theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

// A plain button; with Quiet it's just accent-colored text.
class FlatButton : Button
{
    readonly Theme theme;
    readonly float scale;
    protected bool Hover;

    public FlatButton(Theme theme, float scale)
    {
        this.theme = theme;
        this.scale = scale;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Draw.Begin(e.Graphics, this, theme, scale, Focused && ShowFocusCues);
        var body = RectangleF.Inflate(ClientRectangle, -Ring.Width * scale, -Ring.Width * scale);
        PaintBody(e.Graphics, body, theme, scale);
    }

    protected virtual void PaintBody(Graphics g, RectangleF body, Theme colors, float s)
    {
        Draw.Fill(g, Hover ? colors.FieldHover : colors.Field, body, 6 * s);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, colors.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

// Shows a hotkey. Click it (or press Enter or Space on it) and the next key or mouse button becomes the hotkey.
class HotkeyBox : FlatButton
{
    // Hotkeys are off between these, so that the ones already in use can be typed.
    public Action RecordingStarted, RecordingEnded;
    public Action<Hotkey> Recorded;

    bool recording;
    // The key or button that was just recorded. Recording only ends once it's released: turning
    // hotkeys back on while it's still down could set off the new one.
    Keys waitingForRelease;
    Hotkey hotkey = Hotkey.None;

    public HotkeyBox(Theme theme, float scale) : base(theme, scale) { }

    public bool Recording { get { return recording; } }

    public Hotkey Hotkey
    {
        get { return hotkey; }
        set { hotkey = value; Text = value.DisplayText; Invalidate(); }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (recording) return;
        recording = true;
        waitingForRelease = Keys.None;
        if (RecordingStarted != null) RecordingStarted();
        Invalidate();
    }

    public void StopRecording()
    {
        if (!recording) return;
        recording = false;
        waitingForRelease = Keys.None;
        if (RecordingEnded != null) RecordingEnded();
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        StopRecording();
        base.OnLostFocus(e);
    }

    // Sees every key before the window uses it for navigation or menus.
    public override bool PreProcessMessage(ref Message m)
    {
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_SYSCHAR = 0x106;
        if (!recording) return base.PreProcessMessage(ref m);

        var key = (Keys)m.WParam.ToInt32();
        switch (m.Msg)
        {
            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
                KeyPressed(key);
                return true;
            case WM_KEYUP:
            case WM_SYSKEYUP:
                // Print Screen only ever reports its release.
                if (key == Keys.Snapshot && waitingForRelease == Keys.None) { Record(key); StopRecording(); }
                else if (key == waitingForRelease) StopRecording();
                return true;
            case WM_CHAR:
            case WM_SYSCHAR:
                return true;
        }
        return base.PreProcessMessage(ref m);
    }

    internal void KeyPressed(Keys key)
    {
        if (waitingForRelease != Keys.None || Hotkey.IsModifierKey(key)) return;
        bool alone = HeldModifiers() == Modifiers.None;
        if (key == Keys.Escape && alone) StopRecording();
        else if ((key == Keys.Back || key == Keys.Delete) && alone) { Report(Hotkey.None); waitingForRelease = key; }
        else Record(key);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Keys button = e.Button == MouseButtons.XButton1 ? Keys.XButton1
            : e.Button == MouseButtons.XButton2 ? Keys.XButton2
            : e.Button == MouseButtons.Middle ? Keys.MButton : Keys.None;
        if (recording && waitingForRelease == Keys.None && button != Keys.None) Record(button);
        else base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (recording && Control.MouseButtons == MouseButtons.None
            && (waitingForRelease == Keys.XButton1 || waitingForRelease == Keys.XButton2 || waitingForRelease == Keys.MButton))
            StopRecording();
        else base.OnMouseUp(e);
    }

    void Record(Keys key)
    {
        waitingForRelease = key;
        Report(new Hotkey(HeldModifiers(), key));
    }

    void Report(Hotkey value)
    {
        if (Recorded != null) Recorded(value);
        Invalidate();
    }

    static Modifiers HeldModifiers()
    {
        Keys held = ModifierKeys;
        return ((held & Keys.Alt) != 0 ? Modifiers.Alt : 0)
            | ((held & Keys.Control) != 0 ? Modifiers.Ctrl : 0)
            | ((held & Keys.Shift) != 0 ? Modifiers.Shift : 0)
            | (NativeKeys.IsDown(Keys.LWin) || NativeKeys.IsDown(Keys.RWin) ? Modifiers.Win : 0);
    }

    protected override void PaintBody(Graphics g, RectangleF body, Theme colors, float s)
    {
        bool waiting = recording && waitingForRelease == Keys.None;
        Draw.Fill(g, Hover ? colors.FieldHover : colors.Field, body, 6 * s);
        if (recording) Draw.Outline(g, colors.Accent, 1.5f * s, body, 6 * s);
        TextRenderer.DrawText(g, waiting ? "Press keys..." : Text, Font, ClientRectangle,
            waiting ? colors.Accent : Hotkey.IsSet ? colors.Text : colors.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

static class NativeKeys
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    public static bool IsDown(Keys key) { return GetAsyncKeyState((int)key) < 0; }
}

// A slider that shows its value. Moves by Step, or evenly in multiples with Multiplying (for zoom levels).
class Slider : Control
{
    readonly Theme theme;
    readonly float scale;
    double value;

    public double Minimum, Maximum = 1, Step = 1;
    public bool Multiplying;
    public Func<double, string> Format = v => v.ToString(CultureInfo.CurrentCulture);
    public Action<double> Moved;

    public Slider(Theme theme, float scale)
    {
        this.theme = theme;
        this.scale = scale;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
    }

    public double Value
    {
        get { return value; }
        set
        {
            if (this.value == value) return;
            this.value = value;
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccessibility(this); }

    class SliderAccessibility : ControlAccessibleObject
    {
        readonly Slider slider;
        public SliderAccessibility(Slider slider) : base(slider) { this.slider = slider; }
        public override string Value { get { return slider.Format(slider.Value); } set { } }
    }

    float ValueTextWidth { get { return 52 * scale; } }
    float Knob { get { return 14 * scale; } }
    float TrackLeft { get { return (Ring.Width + 2) * scale + Knob / 2; } }
    float TrackWidth { get { return Width - ValueTextWidth - TrackLeft - Knob / 2; } }

    internal double PositionOf(double v)
    {
        double p = Multiplying ? Math.Log(v / Minimum) / Math.Log(Maximum / Minimum) : (v - Minimum) / (Maximum - Minimum);
        return Math.Max(0, Math.Min(1, p));
    }

    internal double ValueAt(double position)
    {
        position = Math.Max(0, Math.Min(1, position));
        double v = Multiplying ? Minimum * Math.Pow(Maximum / Minimum, position) : Minimum + (Maximum - Minimum) * position;
        return Snap(v);
    }

    double Snap(double v)
    {
        return Math.Max(Minimum, Math.Min(Maximum, Math.Round(v / Step) * Step));
    }

    void MoveTo(double newValue)
    {
        if (newValue == value) return;
        Value = newValue;
        if (Moved != null) Moved(newValue);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button == MouseButtons.Left) MoveTo(ValueAt((e.X - TrackLeft) / TrackWidth));
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) MoveTo(ValueAt((e.X - TrackLeft) / TrackWidth));
        base.OnMouseMove(e);
    }

    protected override bool IsInputKey(Keys key)
    {
        return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Left: case Keys.Down: MoveTo(Snap(value - Step)); break;
            case Keys.Right: case Keys.Up: MoveTo(Snap(value + Step)); break;
            case Keys.PageDown: MoveTo(ValueAt(PositionOf(value) - 0.1)); break;
            case Keys.PageUp: MoveTo(ValueAt(PositionOf(value) + 0.1)); break;
            case Keys.Home: MoveTo(Minimum); break;
            case Keys.End: MoveTo(Maximum); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Draw.Begin(g, this, theme, scale, Focused && ShowFocusCues);
        float middle = Height / 2f, thickness = 4 * scale;
        float x = TrackLeft + (float)PositionOf(value) * TrackWidth;
        Draw.Fill(g, theme.FieldHover, new RectangleF(TrackLeft, middle - thickness / 2, TrackWidth, thickness), thickness / 2);
        if (x > TrackLeft + 1) Draw.Fill(g, theme.Accent, new RectangleF(TrackLeft, middle - thickness / 2, x - TrackLeft, thickness), thickness / 2);
        using (var brush = new SolidBrush(theme.Accent)) g.FillEllipse(brush, x - Knob / 2, middle - Knob / 2, Knob, Knob);

        var textArea = new Rectangle((int)(Width - ValueTextWidth), 0, (int)(ValueTextWidth - (Ring.Width + 1) * scale), Height);
        TextRenderer.DrawText(g, Format(value), Font, textArea, theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
