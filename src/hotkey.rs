//! A key or mouse button, with any modifiers. The text form is also what the settings file holds
//! ("Ctrl+Alt+Z"), with the same key names the first, .NET version of Lupa wrote.

use std::fmt;

/// Same values as the MOD_* flags RegisterHotKey takes.
pub const ALT: u8 = 1;
pub const CTRL: u8 = 2;
pub const SHIFT: u8 = 4;
pub const WIN: u8 = 8;

const MODIFIERS: [(u8, &str); 4] = [(WIN, "Win"), (CTRL, "Ctrl"), (ALT, "Alt"), (SHIFT, "Shift")];

/// Windows virtual key codes.
pub mod key {
    pub const LEFT_BUTTON: u8 = 0x01;
    pub const RIGHT_BUTTON: u8 = 0x02;
    pub const MIDDLE_BUTTON: u8 = 0x04;
    pub const X_BUTTON_1: u8 = 0x05;
    pub const X_BUTTON_2: u8 = 0x06;
    pub const PAGE_UP: u8 = 0x21;
    pub const PAGE_DOWN: u8 = 0x22;
    pub const DOWN: u8 = 0x28;
    pub const PRINT_SCREEN: u8 = 0x2C;
    pub const INSERT: u8 = 0x2D;
    pub const ADD: u8 = 0x6B;
    pub const SUBTRACT: u8 = 0x6D;
    pub const F1: u8 = 0x70;
    pub const F24: u8 = 0x87;
    pub const PAUSE: u8 = 0x13;
    pub const SCROLL_LOCK: u8 = 0x91;
    pub const BROWSER_BACK: u8 = 0xA6;
    pub const LAUNCH_APP_2: u8 = 0xB7;
}

/// Keys that aren't a letter, digit, function key or number pad digit. The first name for a code is the
/// one that's written; the others are only read.
#[rustfmt::skip]
const NAMES: &[(u8, &str)] = &[
    (0x01, "LButton"), (0x02, "RButton"), (0x03, "Cancel"),
    (0x04, "MiddleClick"), (0x04, "MButton"),
    (0x05, "Mouse4"), (0x05, "XButton1"),
    (0x06, "Mouse5"), (0x06, "XButton2"),
    (0x08, "Backspace"), (0x08, "Back"),
    (0x09, "Tab"), (0x0A, "LineFeed"), (0x0C, "Clear"),
    (0x0D, "Enter"), (0x0D, "Return"),
    (0x13, "Pause"),
    (0x14, "CapsLock"), (0x14, "Capital"),
    (0x15, "KanaMode"), (0x15, "HangulMode"), (0x15, "HanguelMode"),
    (0x17, "JunjaMode"), (0x18, "FinalMode"),
    (0x19, "HanjaMode"), (0x19, "KanjiMode"),
    (0x1B, "Escape"), (0x1C, "IMEConvert"), (0x1D, "IMENonconvert"),
    (0x1E, "IMEAceept"), (0x1E, "IMEAccept"), (0x1F, "IMEModeChange"),
    (0x20, "Space"),
    (0x21, "PageUp"), (0x21, "Prior"),
    (0x22, "PageDown"), (0x22, "Next"),
    (0x23, "End"), (0x24, "Home"), (0x25, "Left"), (0x26, "Up"), (0x27, "Right"), (0x28, "Down"),
    (0x29, "Select"), (0x2A, "Print"), (0x2B, "Execute"),
    (0x2C, "PrintScreen"), (0x2C, "Snapshot"),
    (0x2D, "Insert"), (0x2E, "Delete"), (0x2F, "Help"),
    (0x5D, "Apps"), (0x5F, "Sleep"),
    (0x6A, "Num*"), (0x6A, "Multiply"),
    (0x6B, "Num+"), (0x6B, "Add"),
    (0x6C, "Separator"),
    (0x6D, "Num-"), (0x6D, "Subtract"),
    (0x6E, "Decimal"),
    (0x6F, "Num/"), (0x6F, "Divide"),
    (0x90, "NumLock"),
    (0x91, "ScrollLock"), (0x91, "Scroll"),
    (0xA6, "BrowserBack"), (0xA7, "BrowserForward"), (0xA8, "BrowserRefresh"), (0xA9, "BrowserStop"),
    (0xAA, "BrowserSearch"), (0xAB, "BrowserFavorites"), (0xAC, "BrowserHome"),
    (0xAD, "VolumeMute"), (0xAE, "VolumeDown"), (0xAF, "VolumeUp"),
    (0xB0, "MediaNextTrack"), (0xB1, "MediaPreviousTrack"), (0xB2, "MediaStop"), (0xB3, "MediaPlayPause"),
    (0xB4, "LaunchMail"), (0xB5, "SelectMedia"), (0xB6, "LaunchApplication1"), (0xB7, "LaunchApplication2"),
    (0xBA, "Oem1"), (0xBA, "OemSemicolon"),
    (0xBB, "Oemplus"), (0xBC, "Oemcomma"), (0xBD, "OemMinus"), (0xBE, "OemPeriod"),
    (0xBF, "OemQuestion"), (0xBF, "Oem2"),
    (0xC0, "Oemtilde"), (0xC0, "Oem3"),
    (0xDB, "OemOpenBrackets"), (0xDB, "Oem4"),
    (0xDC, "Oem5"), (0xDC, "OemPipe"),
    (0xDD, "Oem6"), (0xDD, "OemCloseBrackets"),
    (0xDE, "Oem7"), (0xDE, "OemQuotes"),
    (0xDF, "Oem8"),
    (0xE2, "OemBackslash"), (0xE2, "Oem102"),
    (0xE5, "ProcessKey"), (0xE7, "Packet"), (0xF6, "Attn"), (0xF7, "Crsel"), (0xF8, "Exsel"),
    (0xF9, "EraseEof"), (0xFA, "Play"), (0xFB, "Zoom"), (0xFC, "NoName"), (0xFD, "Pa1"), (0xFE, "OemClear"),
];

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub struct Hotkey {
    pub modifiers: u8,
    /// 0 means "not set".
    pub key: u8,
}

impl Hotkey {
    pub const NONE: Self = Self { modifiers: 0, key: 0 };

    pub const fn new(modifiers: u8, key: u8) -> Self {
        Self { modifiers, key }
    }

    pub fn is_set(self) -> bool {
        self.key != 0
    }

    pub fn is_mouse(self) -> bool {
        matches!(self.key, key::X_BUTTON_1 | key::X_BUTTON_2 | key::MIDDLE_BUTTON)
    }

    /// Why this can't be used, or None if it can. Without a modifier, most keys would stop working in
    /// every other app. Hotkeys that only exist while zoomed in may also be keys like Page Up.
    pub fn problem(self, only_while_zoomed: bool) -> Option<String> {
        if !self.is_set() {
            return None;
        }
        if is_modifier_key(self.key) || matches!(self.key, key::LEFT_BUTTON | key::RIGHT_BUTTON) {
            return Some("That key can't be a hotkey on its own.".into());
        }
        let fine = self.modifiers & !SHIFT != 0
            || works_alone(self.key)
            || (only_while_zoomed && is_navigation(self.key))
            || (self.key == key::MIDDLE_BUTTON && self.modifiers != 0);
        (!fine).then(|| format!("Add Ctrl, Alt or Win, or {} would stop working in other apps.", self.display_text()))
    }

    /// What people see: like the stored text, but punctuation shows the character it types on this keyboard.
    pub fn display_text(self) -> String {
        if !self.is_set() {
            return "Not set".into();
        }
        let mut name = key_name(self.key);
        if name.starts_with("Oem")
            && let Some(typed) = typed_character(self.key)
        {
            name = typed.to_uppercase().collect();
        }
        self.join(&name)
    }

    fn join(self, key_name: &str) -> String {
        let mut text = String::new();
        for (modifier, name) in MODIFIERS {
            if self.modifiers & modifier != 0 {
                text += name;
                text.push('+');
            }
        }
        text + key_name
    }

    /// Empty text is a hotkey that isn't set; None is text that makes no sense.
    pub fn parse(text: &str) -> Option<Self> {
        let mut rest = text.trim();
        if rest.is_empty() {
            return Some(Self::NONE);
        }
        let mut modifiers = 0;
        // A "+" at the end belongs to the key's name ("Num+").
        while let Some((first, after)) = rest.split_once('+').filter(|(_, after)| !after.is_empty()) {
            let Some((modifier, _)) = MODIFIERS.iter().find(|(_, name)| name.eq_ignore_ascii_case(first.trim())) else {
                break;
            };
            modifiers |= modifier;
            rest = after.trim();
        }
        parse_key(rest).map(|key| Self { modifiers, key })
    }
}

impl fmt::Display for Hotkey {
    fn fmt(&self, f: &mut fmt::Formatter) -> fmt::Result {
        if self.is_set() { f.write_str(&self.join(&key_name(self.key))) } else { Ok(()) }
    }
}

pub fn is_modifier_key(key: u8) -> bool {
    matches!(key, 0x10..=0x12 | 0x5B | 0x5C | 0xA0..=0xA5)
}

fn works_alone(key: u8) -> bool {
    matches!(key, key::F1..=key::F24 | key::BROWSER_BACK..=key::LAUNCH_APP_2 | key::X_BUTTON_1 | key::X_BUTTON_2)
        || matches!(key, key::PAUSE | key::SCROLL_LOCK | key::PRINT_SCREEN | key::INSERT)
}

fn is_navigation(key: u8) -> bool {
    matches!(key, key::PAGE_UP..=key::DOWN | key::ADD | key::SUBTRACT)
}

fn key_name(key: u8) -> String {
    match key {
        b'0'..=b'9' | b'A'..=b'Z' => char::from(key).into(),
        0x60..=0x69 => format!("NumPad{}", key - 0x60),
        key::F1..=key::F24 => format!("F{}", key - key::F1 + 1),
        _ => NAMES.iter().find(|(code, _)| *code == key).map_or_else(|| format!("Key{key}"), |(_, name)| (*name).into()),
    }
}

fn parse_key(text: &str) -> Option<u8> {
    if let Some((code, _)) = NAMES.iter().find(|(_, name)| name.eq_ignore_ascii_case(text)) {
        return Some(*code);
    }
    let text = text.to_ascii_uppercase();
    let number = |prefix: &str| {
        text.strip_prefix(prefix).filter(|n| n.bytes().all(|b| b.is_ascii_digit())).and_then(|n| n.parse::<u8>().ok())
    };
    match text.as_bytes() {
        [only @ (b'0'..=b'9' | b'A'..=b'Z')] => Some(*only),
        [b'D', digit @ b'0'..=b'9'] => Some(*digit),
        _ => number("NUMPAD")
            .filter(|n| *n <= 9)
            .map(|n| 0x60 + n)
            .or_else(|| number("F").filter(|n| (1..=24).contains(n)).map(|n| key::F1 + n - 1))
            .or_else(|| number("KEY").filter(|n| *n > 0 && !is_modifier_key(*n))),
    }
}

/// The character a key types without modifiers, if it types one.
#[cfg(windows)]
fn typed_character(key: u8) -> Option<char> {
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{MAPVK_VK_TO_CHAR, MapVirtualKeyW};
    // The high bit marks a dead key (such as ~ on some layouts); the character is still right.
    let typed = unsafe { MapVirtualKeyW(key.into(), MAPVK_VK_TO_CHAR) } & 0x7FFF;
    char::from_u32(typed).filter(|c| *c > ' ')
}

#[cfg(not(windows))]
fn typed_character(_key: u8) -> Option<char> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    fn parse(text: &str) -> Hotkey {
        Hotkey::parse(text).unwrap_or_else(|| panic!("{text:?} should be a hotkey"))
    }

    #[test]
    fn text_survives_a_round_trip() {
        for text in [
            "Alt+Q",
            "Win+Ctrl+Alt+Shift+Z",
            "Ctrl+1",
            "F8",
            "F24",
            "Alt+PageDown",
            "Ctrl+Num+",
            "Ctrl+Num-",
            "Ctrl+NumPad7",
            "Ctrl+Oemplus",
            "Mouse4",
            "Ctrl+MiddleClick",
            "",
        ] {
            assert_eq!(parse(text).to_string(), text);
        }
    }

    #[test]
    fn every_key_survives_a_round_trip() {
        for key in (1..=255).filter(|key| !is_modifier_key(*key)) {
            let hotkey = Hotkey::new(CTRL, key);
            assert_eq!(Hotkey::parse(&hotkey.to_string()), Some(hotkey), "{hotkey}");
        }
    }

    #[test]
    fn parsing_ignores_case_spaces_and_modifier_order() {
        assert_eq!(parse(" shift + CTRL + z "), Hotkey::new(CTRL | SHIFT, b'Z'));
    }

    #[test]
    fn names_the_old_version_accepted_still_work() {
        assert_eq!(parse("Ctrl+D5"), Hotkey::new(CTRL, b'5'));
        assert_eq!(parse("xbutton1"), Hotkey::new(0, key::X_BUTTON_1));
        assert_eq!(parse("Alt+OemSemicolon"), Hotkey::new(ALT, 0xBA));
    }

    #[test]
    fn nonsense_is_rejected() {
        for text in ["Alt+", "Alt+Banana", "Hyper+Q", "Alt+123", "Ctrl", "Alt+ControlKey", "A,B", "F25", "F0", "+", "é"] {
            assert_eq!(Hotkey::parse(text), None, "{text}");
        }
    }

    #[test]
    fn keys_others_need_are_refused() {
        for (text, anytime, while_zoomed) in [
            ("Alt+Q", true, true),
            ("F8", true, true),
            ("Mouse5", true, true),
            ("Shift+MiddleClick", true, true),
            ("Q", false, false),
            ("Shift+Q", false, false),
            ("MiddleClick", false, false),
            ("PageUp", false, true),
            ("Num+", false, true),
        ] {
            assert_eq!(parse(text).problem(false).is_none(), anytime, "{text}");
            assert_eq!(parse(text).problem(true).is_none(), while_zoomed, "{text} while zoomed");
        }
    }

    #[test]
    fn unset_hotkey_says_so() {
        assert_eq!(Hotkey::NONE.display_text(), "Not set");
        assert_eq!(Hotkey::NONE.problem(false), None);
    }
}
