//! Everything the user can change, stored as "name = value" lines. Unknown lines and values that don't
//! parse are ignored, and numbers are kept within limits, so a hand-edited file can't break Lupa.

use std::fmt::{Display, Write as _};
use std::path::{Path, PathBuf};
use std::{fs, io};

use crate::hotkey::{ALT, Hotkey};

pub const LOWEST_ZOOM: f64 = 1.0;
pub const HIGHEST_ZOOM: f64 = 20.0;

#[derive(Clone, Debug, PartialEq)]
pub struct Settings {
    pub zoom_hotkey: Hotkey,
    pub zoom_in_hotkey: Hotkey,
    pub zoom_out_hotkey: Hotkey,
    pub spotlight_hotkey: Hotkey,
    /// Zoom only while the hotkey is held, instead of switching on and off with each press.
    pub hold_to_zoom: bool,

    pub start_zoom: f64,
    pub min_zoom: f64,
    pub max_zoom: f64,
    pub remember_zoom: bool,
    /// Zoom level when zoom was last switched off, or 0 if there isn't one yet.
    pub last_zoom: f64,
    pub scroll_to_zoom: bool,
    /// How much one wheel notch changes the zoom, in percent.
    pub scroll_step: f64,
    /// Follows Windows' "Animation effects" until the user chooses.
    pub smooth_zoom: bool,
    /// Whether the mouse cursor stays visible while zoomed.
    pub show_cursor: bool,

    pub spotlight: bool,
    /// Radius and soft edge are in pixels as seen on screen, whatever the zoom.
    pub spotlight_radius: f64,
    pub spotlight_edge: f64,
    /// 0 = no dimming, 100 = solid black.
    pub spotlight_darkness: f64,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            zoom_hotkey: Hotkey::new(ALT, b'Q'),
            zoom_in_hotkey: Hotkey::NONE,
            zoom_out_hotkey: Hotkey::NONE,
            spotlight_hotkey: Hotkey::NONE,
            hold_to_zoom: false,
            start_zoom: 2.0,
            min_zoom: LOWEST_ZOOM,
            max_zoom: HIGHEST_ZOOM,
            remember_zoom: false,
            last_zoom: 0.0,
            scroll_to_zoom: true,
            scroll_step: 25.0,
            smooth_zoom: system_animates(),
            show_cursor: true,
            spotlight: true,
            spotlight_radius: 200.0,
            spotlight_edge: 40.0,
            spotlight_darkness: 67.0,
        }
    }
}

#[cfg(windows)]
fn system_animates() -> bool {
    use windows_sys::Win32::UI::WindowsAndMessaging::{SPI_GETCLIENTAREAANIMATION, SystemParametersInfoW};
    let mut animates = 1i32;
    let ok = unsafe { SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, (&raw mut animates).cast(), 0) };
    ok == 0 || animates != 0
}

#[cfg(not(windows))]
fn system_animates() -> bool {
    true
}

impl Settings {
    /// Zoom multiplier for one wheel notch.
    pub fn step_factor(&self) -> f64 {
        1.0 + self.scroll_step / 100.0
    }

    pub fn clamp_zoom(&self, level: f64) -> f64 {
        level.min(self.max_zoom).max(self.min_zoom)
    }

    /// The level to zoom to when zoom is switched on. Leaving at 1x isn't worth remembering: the hotkey
    /// would then seem to do nothing.
    pub fn initial_zoom(&self) -> f64 {
        self.clamp_zoom(if self.remember_zoom && self.last_zoom > 1.01 { self.last_zoom } else { self.start_zoom })
    }

    /// Applies a change to one limit so that the other settings still make sense.
    pub fn normalize(&mut self) {
        self.min_zoom = self.min_zoom.clamp(LOWEST_ZOOM, 10.0);
        self.max_zoom = self.max_zoom.clamp(self.min_zoom.max(2.0), HIGHEST_ZOOM);
        self.start_zoom = self.clamp_zoom(self.start_zoom);
        self.last_zoom = self.last_zoom.clamp(0.0, HIGHEST_ZOOM);
        self.scroll_step = self.scroll_step.clamp(5.0, 100.0);
        self.spotlight_radius = self.spotlight_radius.clamp(50.0, 600.0);
        self.spotlight_edge = self.spotlight_edge.clamp(0.0, 200.0);
        self.spotlight_darkness = self.spotlight_darkness.clamp(10.0, 100.0);
    }

    pub fn serialize(&self) -> String {
        let mut text = String::from("# Lupa's settings. Change them from the tray icon, or here while Lupa is closed.\r\n");
        let mut add = |name: &str, value: &dyn Display| {
            let line = format!("{name} = {value}");
            let _ = write!(text, "{}\r\n", line.trim_end());
        };
        let rounded = |value: f64| (value * 100.0).round() / 100.0;

        add("zoom_hotkey", &self.zoom_hotkey);
        add("zoom_in_hotkey", &self.zoom_in_hotkey);
        add("zoom_out_hotkey", &self.zoom_out_hotkey);
        add("spotlight_hotkey", &self.spotlight_hotkey);
        add("hold_to_zoom", &self.hold_to_zoom);
        add("start_zoom", &rounded(self.start_zoom));
        add("min_zoom", &rounded(self.min_zoom));
        add("max_zoom", &rounded(self.max_zoom));
        add("remember_zoom", &self.remember_zoom);
        add("last_zoom", &rounded(self.last_zoom));
        add("scroll_to_zoom", &self.scroll_to_zoom);
        add("scroll_step_percent", &rounded(self.scroll_step));
        add("smooth_zoom", &self.smooth_zoom);
        add("show_cursor", &self.show_cursor);
        add("spotlight", &self.spotlight);
        add("spotlight_radius", &rounded(self.spotlight_radius));
        add("spotlight_edge", &rounded(self.spotlight_edge));
        add("spotlight_darkness_percent", &rounded(self.spotlight_darkness));
        text
    }

    pub fn parse(text: &str) -> Self {
        let mut settings = Self::default();
        for line in text.trim_start_matches('\u{feff}').lines() {
            if line.trim_start().starts_with('#') {
                continue;
            }
            if let Some((name, value)) = line.split_once('=') {
                settings.read(&name.trim().to_ascii_lowercase(), value.trim());
            }
        }
        settings.normalize();
        settings
    }

    fn read(&mut self, name: &str, value: &str) {
        match name {
            // Without its zoom hotkey Lupa can't do anything, so that one can't be empty.
            "zoom_hotkey" => read_hotkey(value, false, &mut self.zoom_hotkey, true),
            "zoom_in_hotkey" => read_hotkey(value, true, &mut self.zoom_in_hotkey, false),
            "zoom_out_hotkey" => read_hotkey(value, true, &mut self.zoom_out_hotkey, false),
            "spotlight_hotkey" => read_hotkey(value, false, &mut self.spotlight_hotkey, false),
            "hold_to_zoom" => read_flag(value, &mut self.hold_to_zoom),
            "start_zoom" => read_number(value, &mut self.start_zoom),
            "min_zoom" => read_number(value, &mut self.min_zoom),
            "max_zoom" => read_number(value, &mut self.max_zoom),
            "remember_zoom" => read_flag(value, &mut self.remember_zoom),
            "last_zoom" => read_number(value, &mut self.last_zoom),
            "scroll_to_zoom" => read_flag(value, &mut self.scroll_to_zoom),
            "scroll_step_percent" => read_number(value, &mut self.scroll_step),
            "smooth_zoom" => read_flag(value, &mut self.smooth_zoom),
            "show_cursor" => read_flag(value, &mut self.show_cursor),
            "spotlight" => read_flag(value, &mut self.spotlight),
            "spotlight_radius" => read_number(value, &mut self.spotlight_radius),
            "spotlight_edge" => read_number(value, &mut self.spotlight_edge),
            "spotlight_darkness_percent" => read_number(value, &mut self.spotlight_darkness),
            _ => {}
        }
    }

    /// A settings file next to the exe wins, so Lupa can be carried around with its settings.
    pub fn find_path(exe_folder: &Path, user_folder: &Path) -> PathBuf {
        let portable = exe_folder.join("Lupa.ini");
        if portable.exists() { portable } else { user_folder.join("Lupa").join("Lupa.ini") }
    }

    /// The defaults if there's no file yet, or it can't be read.
    pub fn load(path: &Path) -> Self {
        fs::read(path).map_or_else(|_| Self::default(), |bytes| Self::parse(&String::from_utf8_lossy(&bytes)))
    }

    /// Writes text from `serialize`, creating the folder if needed.
    pub fn write(path: &Path, text: &str) -> io::Result<()> {
        if let Some(folder) = path.parent() {
            fs::create_dir_all(folder)?;
        }
        fs::write(path, text)
    }
}

fn read_hotkey(text: &str, only_while_zoomed: bool, field: &mut Hotkey, required: bool) {
    if let Some(hotkey) = Hotkey::parse(text)
        && hotkey.problem(only_while_zoomed).is_none()
        && (hotkey.is_set() || !required)
    {
        *field = hotkey;
    }
}

fn read_flag(text: &str, field: &mut bool) {
    if let Ok(flag) = text.to_ascii_lowercase().parse() {
        *field = flag;
    }
}

fn read_number(text: &str, field: &mut f64) {
    if let Ok(number) = text.parse::<f64>()
        && number.is_finite()
    {
        *field = number;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::hotkey::{CTRL, key};

    #[test]
    fn defaults_match_what_lupa_always_did() {
        let settings = Settings::default();
        assert_eq!(settings.zoom_hotkey.to_string(), "Alt+Q");
        assert!(!settings.hold_to_zoom && !settings.remember_zoom && settings.show_cursor);
        assert_eq!(settings.initial_zoom(), 2.0);
        assert_eq!(settings.step_factor(), 1.25);
    }

    #[test]
    fn everything_survives_a_round_trip() {
        let settings = Settings {
            zoom_hotkey: Hotkey::new(0, key::X_BUTTON_1),
            zoom_in_hotkey: Hotkey::new(0, key::PAGE_UP),
            zoom_out_hotkey: Hotkey::new(0, key::PAGE_DOWN),
            spotlight_hotkey: Hotkey::new(CTRL | ALT, b'S'),
            hold_to_zoom: true,
            start_zoom: 2.5,
            min_zoom: 1.5,
            max_zoom: 12.0,
            remember_zoom: true,
            last_zoom: 3.75,
            scroll_to_zoom: false,
            scroll_step: 40.0,
            smooth_zoom: false,
            show_cursor: false,
            spotlight: false,
            spotlight_radius: 300.0,
            spotlight_edge: 0.0,
            spotlight_darkness: 80.0,
        };
        assert_eq!(Settings::parse(&settings.serialize()), settings);
    }

    // Written by Lupa 1.1.0, the .NET version.
    #[test]
    fn reads_files_from_the_old_version() {
        let settings = Settings::parse(
            "# Lupa's settings. Change them from the tray icon, or here while Lupa is closed.\r\nzoom_hotkey = Ctrl+Oemtilde\r\n\
             zoom_in_hotkey = Num+\r\nzoom_out_hotkey =\r\nhold_to_zoom = true\r\nstart_zoom = 3.25\r\nsmooth_zoom = false\r\n",
        );
        assert_eq!(settings.zoom_hotkey, Hotkey::new(CTRL, 0xC0));
        assert_eq!(settings.zoom_in_hotkey, Hotkey::new(0, key::ADD));
        assert!(!settings.zoom_out_hotkey.is_set() && settings.hold_to_zoom && !settings.smooth_zoom);
        assert_eq!(settings.start_zoom, 3.25);
    }

    #[test]
    fn bad_values_fall_back_to_safe_ones() {
        let settings = Settings::parse(
            "zoom_hotkey = Q\nzoom_in_hotkey = banana\nstart_zoom = lots\nmax_zoom = 9999\nmin_zoom = -4\n\
             spotlight_darkness_percent = NaN\nspotlight_radius = inf\nhold_to_zoom = maybe\nunknown = 1\ngarbage\n# spotlight = false\n",
        );
        assert_eq!(settings, Settings::default());
    }

    #[test]
    fn zoom_hotkey_cannot_be_empty_but_others_can() {
        let settings = Settings::parse("zoom_hotkey =\nspotlight_hotkey =\n");
        assert_eq!(settings.zoom_hotkey.to_string(), "Alt+Q");
        assert!(!settings.spotlight_hotkey.is_set());
    }

    #[test]
    fn remembered_zoom_is_used_only_when_it_makes_sense() {
        for (remember_zoom, last_zoom, expected) in [
            (false, 6.0, 2.0),
            (true, 6.0, 6.0),
            (true, 1.0, 2.0),   // left at 1x
            (true, 0.0, 2.0),   // never zoomed
            (true, 15.0, 10.0), // above the limit since lowered
        ] {
            let settings = Settings { remember_zoom, last_zoom, max_zoom: 10.0, ..Settings::default() };
            assert_eq!(settings.initial_zoom(), expected);
        }
    }

    #[test]
    fn limits_stay_in_order() {
        let mut settings = Settings { min_zoom: 8.0, max_zoom: 3.0, start_zoom: 2.0, ..Settings::default() };
        settings.normalize();
        assert!(settings.min_zoom <= settings.start_zoom && settings.start_zoom <= settings.max_zoom);
    }

    #[test]
    fn saves_and_loads_and_prefers_the_file_next_to_the_exe() {
        let folder = std::env::temp_dir().join(format!("lupa-test-{}", std::process::id()));
        let (exe, user) = (folder.join("exe"), folder.join("user"));
        let path = Settings::find_path(&exe, &user);
        assert_eq!(path, user.join("Lupa").join("Lupa.ini"));
        assert_eq!(Settings::load(&path).start_zoom, 2.0);
        Settings::write(&path, &Settings { start_zoom: 4.0, ..Settings::default() }.serialize()).unwrap();
        assert_eq!(Settings::load(&path).start_zoom, 4.0);

        Settings::write(&exe.join("Lupa.ini"), "").unwrap();
        assert_eq!(Settings::find_path(&exe, &user), exe.join("Lupa.ini"));
        fs::remove_dir_all(folder).unwrap();
    }
}
