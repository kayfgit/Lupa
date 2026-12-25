using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

// Everything the user can change, stored as "name = value" lines. Unknown lines and values that don't
// parse are ignored, and numbers are kept within limits, so a hand-edited file can't break Lupa.
class Settings
{
    public const double LowestZoom = 1, HighestZoom = 20;

    public Hotkey ZoomHotkey = new Hotkey(Modifiers.Alt, System.Windows.Forms.Keys.Q);
    public Hotkey ZoomInHotkey = Hotkey.None;
    public Hotkey ZoomOutHotkey = Hotkey.None;
    public Hotkey SpotlightHotkey = Hotkey.None;
    // Zoom only while the hotkey is held, instead of switching on and off with each press.
    public bool HoldToZoom = false;

    public double StartZoom = 2;
    public double MinZoom = LowestZoom;
    public double MaxZoom = HighestZoom;
    public bool RememberZoom = false;
    // Zoom level when zoom was last switched off, or 0 if there isn't one yet.
    public double LastZoom = 0;
    public bool ScrollToZoom = true;
    // How much one wheel notch changes the zoom, in percent.
    public double ScrollStep = 25;
    // Follows Windows' "Animation effects" until the user chooses.
    public bool SmoothZoom = WindowsAnimates();
    // Whether the mouse cursor stays visible while zoomed.
    public bool ShowCursor = true;

    public bool Spotlight = true;
    // Radius and soft edge are in pixels as seen on screen, whatever the zoom.
    public double SpotlightRadius = 200;
    public double SpotlightEdge = 40;
    // 0 = no dimming, 100 = solid black.
    public double SpotlightDarkness = 67;

    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int param, out bool value, int flags);

    static bool WindowsAnimates()
    {
        const int SPI_GETCLIENTAREAANIMATION = 0x1042;
        bool animates;
        return !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out animates, 0) || animates;
    }

    // Zoom multiplier for one wheel notch.
    public double StepFactor { get { return 1 + ScrollStep / 100; } }

    public double ClampZoom(double level) { return Clamp(level, MinZoom, MaxZoom); }

    // The level to zoom to when zoom is switched on. Leaving at 1x isn't worth remembering:
    // the hotkey would then seem to do nothing.
    public double InitialZoom()
    {
        return ClampZoom(RememberZoom && LastZoom > 1.01 ? LastZoom : StartZoom);
    }

    // Applies a change to one limit so that the other settings still make sense.
    public void Normalize()
    {
        MinZoom = Clamp(MinZoom, LowestZoom, 10);
        MaxZoom = Clamp(MaxZoom, Math.Max(2, MinZoom), HighestZoom);
        StartZoom = ClampZoom(StartZoom);
        LastZoom = Clamp(LastZoom, 0, HighestZoom);
        ScrollStep = Clamp(ScrollStep, 5, 100);
        SpotlightRadius = Clamp(SpotlightRadius, 50, 600);
        SpotlightEdge = Clamp(SpotlightEdge, 0, 200);
        SpotlightDarkness = Clamp(SpotlightDarkness, 10, 100);
    }

    static double Clamp(double value, double min, double max)
    {
        return Math.Max(min, Math.Min(max, value));
    }

    // Used by "Reset to defaults"; keeps the object, since others hold on to it.
    public void CopyFrom(Settings other)
    {
        foreach (var field in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
            field.SetValue(this, field.GetValue(other));
    }

    public string Serialize()
    {
        var text = new StringBuilder();
        text.AppendLine("# Lupa's settings. Change them from the tray icon, or here while Lupa is closed.");
        Action<string, string> add = (name, value) => text.AppendLine((name + " = " + value).TrimEnd());
        Action<string, bool> flag = (name, value) => add(name, value ? "true" : "false");
        Action<string, double> number = (name, value) => add(name, Math.Round(value, 2).ToString(CultureInfo.InvariantCulture));

        add("zoom_hotkey", ZoomHotkey.ToString());
        add("zoom_in_hotkey", ZoomInHotkey.ToString());
        add("zoom_out_hotkey", ZoomOutHotkey.ToString());
        add("spotlight_hotkey", SpotlightHotkey.ToString());
        flag("hold_to_zoom", HoldToZoom);
        number("start_zoom", StartZoom);
        number("min_zoom", MinZoom);
        number("max_zoom", MaxZoom);
        flag("remember_zoom", RememberZoom);
        number("last_zoom", LastZoom);
        flag("scroll_to_zoom", ScrollToZoom);
        number("scroll_step_percent", ScrollStep);
        flag("smooth_zoom", SmoothZoom);
        flag("show_cursor", ShowCursor);
        flag("spotlight", Spotlight);
        number("spotlight_radius", SpotlightRadius);
        number("spotlight_edge", SpotlightEdge);
        number("spotlight_darkness_percent", SpotlightDarkness);
        return text.ToString();
    }

    public static Settings Parse(string text)
    {
        var settings = new Settings();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            int equals = line.IndexOf('=');
            if (equals > 0 && !line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                values[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
        }

        ReadHotkey(values, "zoom_hotkey", false, ref settings.ZoomHotkey);
        ReadHotkey(values, "zoom_in_hotkey", true, ref settings.ZoomInHotkey);
        ReadHotkey(values, "zoom_out_hotkey", true, ref settings.ZoomOutHotkey);
        ReadHotkey(values, "spotlight_hotkey", false, ref settings.SpotlightHotkey);
        // Without its zoom hotkey Lupa can't do anything.
        if (!settings.ZoomHotkey.IsSet) settings.ZoomHotkey = new Settings().ZoomHotkey;

        ReadFlag(values, "hold_to_zoom", ref settings.HoldToZoom);
        ReadNumber(values, "start_zoom", ref settings.StartZoom);
        ReadNumber(values, "min_zoom", ref settings.MinZoom);
        ReadNumber(values, "max_zoom", ref settings.MaxZoom);
        ReadFlag(values, "remember_zoom", ref settings.RememberZoom);
        ReadNumber(values, "last_zoom", ref settings.LastZoom);
        ReadFlag(values, "scroll_to_zoom", ref settings.ScrollToZoom);
        ReadNumber(values, "scroll_step_percent", ref settings.ScrollStep);
        ReadFlag(values, "smooth_zoom", ref settings.SmoothZoom);
        ReadFlag(values, "show_cursor", ref settings.ShowCursor);
        ReadFlag(values, "spotlight", ref settings.Spotlight);
        ReadNumber(values, "spotlight_radius", ref settings.SpotlightRadius);
        ReadNumber(values, "spotlight_edge", ref settings.SpotlightEdge);
        ReadNumber(values, "spotlight_darkness_percent", ref settings.SpotlightDarkness);
        settings.Normalize();
        return settings;
    }

    static void ReadHotkey(Dictionary<string, string> values, string name, bool onlyWhileZoomed, ref Hotkey field)
    {
        string text;
        Hotkey hotkey;
        if (values.TryGetValue(name, out text) && Hotkey.TryParse(text, out hotkey) && hotkey.Problem(onlyWhileZoomed) == null)
            field = hotkey;
    }

    static void ReadFlag(Dictionary<string, string> values, string name, ref bool field)
    {
        string text;
        bool flag;
        if (values.TryGetValue(name, out text) && bool.TryParse(text, out flag)) field = flag;
    }

    static void ReadNumber(Dictionary<string, string> values, string name, ref double field)
    {
        string text;
        double number;
        if (values.TryGetValue(name, out text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && !double.IsNaN(number))
            field = number;
    }

    // A settings file next to the exe wins, so Lupa can be carried around with its settings.
    public static string FindPath(string exeFolder)
    {
        string portable = Path.Combine(exeFolder, "Lupa.ini");
        if (File.Exists(portable)) return portable;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lupa", "Lupa.ini");
    }

    public static Settings Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new Settings();
        }
        catch (IOException) { return new Settings(); }
        catch (UnauthorizedAccessException) { return new Settings(); }
    }

    // Writes text from Serialize. Returns false if the file couldn't be written; the settings still
    // apply until Lupa closes.
    public static bool Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
