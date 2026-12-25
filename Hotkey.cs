using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[Flags]
enum Modifiers
{
    // Same values as the MOD_* flags RegisterHotKey takes.
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

// A key or mouse button, with any modifiers. Immutable; Hotkey.None means "not set".
// ToString and TryParse use the same text, which is also what the settings file holds ("Ctrl+Alt+Z").
sealed class Hotkey
{
    public static readonly Hotkey None = new Hotkey(Modifiers.None, Keys.None);

    public readonly Modifiers Modifiers;
    public readonly Keys Key;

    static readonly Modifiers[] ModifierOrder = { Modifiers.Win, Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift };

    // Friendlier names than the Keys enum's own. Digits are added below.
    static readonly Dictionary<Keys, string> Names = new Dictionary<Keys, string>
    {
        { Keys.XButton1, "Mouse4" },
        { Keys.XButton2, "Mouse5" },
        { Keys.MButton, "MiddleClick" },
        { Keys.PageUp, "PageUp" },
        { Keys.PageDown, "PageDown" },
        { Keys.Return, "Enter" },
        { Keys.Back, "Backspace" },
        { Keys.Capital, "CapsLock" },
        { Keys.Scroll, "ScrollLock" },
        { Keys.Snapshot, "PrintScreen" },
        { Keys.Add, "Num+" },
        { Keys.Subtract, "Num-" },
        { Keys.Multiply, "Num*" },
        { Keys.Divide, "Num/" },
    };

    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    const uint MAPVK_VK_TO_CHAR = 2;

    static Hotkey()
    {
        for (int i = 0; i <= 9; i++) Names[Keys.D0 + i] = i.ToString(CultureInfo.InvariantCulture);
    }

    public Hotkey(Modifiers modifiers, Keys key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    public bool IsSet { get { return Key != Keys.None; } }

    public bool IsMouse { get { return Key == Keys.XButton1 || Key == Keys.XButton2 || Key == Keys.MButton; } }

    public static bool IsModifierKey(Keys key)
    {
        switch (key)
        {
            case Keys.ShiftKey:
            case Keys.LShiftKey:
            case Keys.RShiftKey:
            case Keys.ControlKey:
            case Keys.LControlKey:
            case Keys.RControlKey:
            case Keys.Menu:
            case Keys.LMenu:
            case Keys.RMenu:
            case Keys.LWin:
            case Keys.RWin:
                return true;
        }
        return false;
    }

    // Why this can't be used, or null if it can. Without a modifier, most keys would stop working in
    // every other app. Hotkeys that only exist while zoomed in may also be keys like Page Up.
    public string Problem(bool onlyWhileZoomed)
    {
        if (!IsSet) return null;
        if (IsModifierKey(Key) || Key == Keys.LButton || Key == Keys.RButton) return "That key can't be a hotkey on its own.";
        if ((Modifiers & ~Modifiers.Shift) != 0 || WorksAlone(Key)) return null;
        if (onlyWhileZoomed && IsNavigation(Key)) return null;
        if (Key == Keys.MButton && Modifiers != Modifiers.None) return null;
        return "Add Ctrl, Alt or Win, or " + DisplayText + " would stop working in other apps.";
    }

    static bool WorksAlone(Keys key)
    {
        return (key >= Keys.F1 && key <= Keys.F24)
            || (key >= Keys.BrowserBack && key <= Keys.LaunchApplication2)
            || key == Keys.XButton1 || key == Keys.XButton2
            || key == Keys.Pause || key == Keys.Scroll || key == Keys.Snapshot || key == Keys.Insert;
    }

    static bool IsNavigation(Keys key)
    {
        return (key >= Keys.PageUp && key <= Keys.Down) || key == Keys.Add || key == Keys.Subtract;
    }

    public override string ToString() { return Join(StoredName(Key)); }

    // What people see: like ToString, but punctuation shows the character it types on this keyboard.
    public string DisplayText
    {
        get
        {
            if (!IsSet) return "Not set";
            string name = StoredName(Key);
            if (name.StartsWith("Oem", StringComparison.Ordinal))
            {
                // The high bit marks a dead key (such as ~ on some layouts); the character is still right.
                char typed = (char)(MapVirtualKey((uint)Key, MAPVK_VK_TO_CHAR) & 0x7FFF);
                if (typed > ' ') name = char.ToUpper(typed, CultureInfo.CurrentCulture).ToString();
            }
            return Join(name);
        }
    }

    string Join(string keyName)
    {
        if (!IsSet) return "";
        var parts = new List<string>();
        foreach (var modifier in ModifierOrder)
            if ((Modifiers & modifier) != 0) parts.Add(modifier.ToString());
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    static string StoredName(Keys key)
    {
        string name;
        return Names.TryGetValue(key, out name) ? name : key.ToString();
    }

    public static bool TryParse(string text, out Hotkey hotkey)
    {
        hotkey = None;
        text = (text ?? "").Trim();
        if (text == "") return true;

        var modifiers = Modifiers.None;
        while (true)
        {
            int plus = text.IndexOf('+');
            // A "+" at the end belongs to the key's name ("Num+").
            if (plus <= 0 || plus == text.Length - 1) break;
            Modifiers modifier;
            if (!TryParseModifier(text.Substring(0, plus).Trim(), out modifier)) break;
            modifiers |= modifier;
            text = text.Substring(plus + 1).Trim();
        }

        Keys key;
        if (!TryParseKey(text, out key)) return false;
        hotkey = new Hotkey(modifiers, key);
        return true;
    }

    static bool TryParseModifier(string text, out Modifiers modifier)
    {
        foreach (var candidate in ModifierOrder)
        {
            if (string.Equals(text, candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                modifier = candidate;
                return true;
            }
        }
        modifier = Modifiers.None;
        return false;
    }

    static bool TryParseKey(string text, out Keys key)
    {
        foreach (var pair in Names)
        {
            if (string.Equals(text, pair.Value, StringComparison.OrdinalIgnoreCase))
            {
                key = pair.Key;
                return true;
            }
        }
        // Enum parsing would also accept bare numbers and lists; only names make sense here.
        key = Keys.None;
        return text != "" && char.IsLetter(text[0]) && text.IndexOf(',') < 0
            && Enum.TryParse(text, true, out key) && key != Keys.None && (key & Keys.Modifiers) == 0 && !IsModifierKey(key);
    }

    public override bool Equals(object other)
    {
        var hotkey = other as Hotkey;
        return hotkey != null && hotkey.Modifiers == Modifiers && hotkey.Key == Key;
    }

    public override int GetHashCode() { return ((int)Modifiers << 16) ^ (int)Key; }
}
