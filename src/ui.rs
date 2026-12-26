//! The settings window. It has a thread of its own, started the first time it's opened. Changes apply
//! right away, so there's nothing to save or cancel.

use std::cell::RefCell;
use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::ptr::null_mut;
use std::rc::Rc;
use std::sync::OnceLock;
use std::thread;
use std::time::Duration;

use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use slint::{CloseRequestResponse, ComponentHandle, ModelRc, PhysicalPosition, Timer, VecModel};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::{DWMWA_CAPTION_COLOR, DWMWA_USE_IMMERSIVE_DARK_MODE, DwmSetWindowAttribute};
use windows_sys::Win32::Graphics::Gdi::{GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromPoint};
use windows_sys::Win32::System::Threading::GetCurrentThreadId;
use windows_sys::Win32::UI::Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW};
use windows_sys::Win32::UI::HiDpi::{GetDpiForMonitor, MDT_EFFECTIVE_DPI};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, GetCursorPos, HC_ACTION, HHOOK, MOUSEHOOKSTRUCTEX, SPI_GETHIGHCONTRAST, SetForegroundWindow,
    SetWindowsHookExW, SystemParametersInfoW, UnhookWindowsHookEx, WH_KEYBOARD, WH_MOUSE, WM_MBUTTONDOWN, WM_MBUTTONUP,
    WM_XBUTTONDOWN, WM_XBUTTONUP,
};

use lupa::hotkey::{Hotkey, is_modifier_key, key};
use lupa::settings::Settings;

use crate::win::app::{self, Command};
use crate::win::startup;

slint::include_modules!();

const DEFAULT_HINT: &str = "Click a hotkey to change it. Extra mouse buttons work too.";
const ESCAPE: u8 = 0x1B;
const BACKSPACE: u8 = 0x08;
const DELETE: u8 = 0x2E;

/// The rows with hotkeys, in the order settings.slint has them.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Row {
    Zoom,
    ZoomIn,
    ZoomOut,
    Spotlight,
}

impl Row {
    const ALL: [Self; 4] = [Self::Zoom, Self::ZoomIn, Self::ZoomOut, Self::Spotlight];

    fn name(self) -> &'static str {
        ["Zoom", "Zoom in", "Zoom out", "Spotlight on or off"][self as usize]
    }

    fn hotkey(self, settings: &mut Settings) -> &mut Hotkey {
        match self {
            Self::Zoom => &mut settings.zoom_hotkey,
            Self::ZoomIn => &mut settings.zoom_in_hotkey,
            Self::ZoomOut => &mut settings.zoom_out_hotkey,
            Self::Spotlight => &mut settings.spotlight_hotkey,
        }
    }

    fn only_while_zoomed(self) -> bool {
        matches!(self, Self::ZoomIn | Self::ZoomOut)
    }

    /// Lupa can't do anything without its zoom hotkey.
    fn required(self) -> bool {
        self == Self::Zoom
    }
}

/// Why this hotkey can't be used for this row, or None if it can.
fn problem_with(hotkey: Hotkey, row: Row, settings: &Settings, is_free: impl Fn(Hotkey) -> bool) -> Option<String> {
    let mut settings = settings.clone();
    if !hotkey.is_set() {
        return row.required().then(|| "Lupa needs a hotkey for zooming.".into());
    }
    if hotkey == *row.hotkey(&mut settings) {
        return None;
    }
    if let Some(problem) = hotkey.problem(row.only_while_zoomed()) {
        return Some(problem);
    }
    if Row::ALL.iter().any(|other| *other.hotkey(&mut settings) == hotkey) {
        return Some(format!("Lupa already uses {} for something else.", hotkey.display_text()));
    }
    (!is_free(hotkey)).then(|| format!("{} is used by another app or by Windows. Try a different one.", hotkey.display_text()))
}

/// Reading a new hotkey. It only ends once the key is released: turning hotkeys back on while it's
/// still down could set off the new one.
struct Recording {
    row: Row,
    waiting_for_release: Option<u8>,
    hooks: [HHOOK; 2],
}

impl Drop for Recording {
    fn drop(&mut self) {
        for hook in self.hooks {
            unsafe { UnhookWindowsHookEx(hook) };
        }
    }
}

struct Open {
    window: SettingsWindow,
    settings: RefCell<Settings>,
    recording: RefCell<Option<Recording>>,
}

thread_local! {
    static OPEN: RefCell<Option<Rc<Open>>> = const { RefCell::new(None) };
}

fn current() -> Option<Rc<Open>> {
    OPEN.with_borrow(Clone::clone)
}

/// Opens the settings window, or brings it to the front. `hotkey_taken` is whether another app has the
/// zoom hotkey.
pub fn show(settings: Settings, hotkey_taken: bool) {
    static STARTED: OnceLock<()> = OnceLock::new();
    let mut request = Some(move || open(settings, hotkey_taken));
    STARTED.get_or_init(|| {
        let first = request.take();
        // Waits for the thread to be ready, so that a second request can't get there too early.
        let (ready, is_ready) = std::sync::mpsc::channel();
        let run = move || {
            let selected = slint::BackendSelector::new().backend_name("winit".into()).renderer_name("software".into()).select();
            if let (Ok(()), Some(first)) = (selected, first) {
                let _ = slint::invoke_from_event_loop(first);
            }
            let _ = ready.send(());
            let _ = slint::run_event_loop_until_quit();
        };
        if thread::Builder::new().name("settings".into()).spawn(run).is_ok() {
            let _ = is_ready.recv_timeout(Duration::from_secs(5));
        }
    });
    if let Some(request) = request {
        let _ = slint::invoke_from_event_loop(request);
    }
}

fn open(settings: Settings, hotkey_taken: bool) {
    let open = match current() {
        Some(open) => {
            open.settings.replace(settings);
            open
        }
        None => match create(settings) {
            Ok(open) => open,
            Err(_) => return,
        },
    };
    open.refresh();
    open.window.window().set_minimized(false);
    if hotkey_taken {
        let hotkey = open.settings.borrow().zoom_hotkey.display_text();
        open.hint(&format!("{hotkey} is used by another app, so it doesn't zoom. Click it to choose a different one."), true);
    }
    // The real window exists only after this event is done.
    Timer::single_shot(Duration::ZERO, move || {
        open.style_title_bar();
        if let Some(window) = open.native() {
            unsafe { SetForegroundWindow(window) };
        }
    });
}

fn create(settings: Settings) -> Result<Rc<Open>, slint::PlatformError> {
    let window = SettingsWindow::new()?;
    window.global::<Theme>().set_contrast(high_contrast());
    let open = Rc::new(Open { window, settings: RefCell::new(settings), recording: RefCell::new(None) });
    open.hint(DEFAULT_HINT, false);

    // Each callback finds the open window by itself, so none of them keeps it alive.
    let with = |action: fn(&Open)| move || _ = current().map(|open| action(&open));
    let window = &open.window;
    window.on_edited(with(Open::edited));
    window.on_mode_changed(with(|open| {
        let hold = open.settings.borrow().hold_to_zoom;
        open.hint(
            if hold { "Zoom stays on only while you hold the hotkey." } else { "Press the hotkey to zoom, and again to stop." },
            false,
        );
    }));
    window.on_startup_changed(startup::set);
    window.on_reset(with(|open| {
        open.settings.replace(Settings::default());
        app::send(Command::Reset);
        open.hint(DEFAULT_HINT, false);
        open.refresh();
    }));
    window.on_record(|row| {
        if let (Some(open), Some(row)) = (current(), usize::try_from(row).ok().and_then(|row| Row::ALL.get(row))) {
            open.start_recording(*row);
        }
    });
    window.on_cancel_recording(with(Open::stop_recording));
    window.on_theme_changed(with(Open::style_title_bar));
    window.on_dismiss(close);
    window.window().on_close_requested(|| {
        close();
        CloseRequestResponse::HideWindow
    });

    open.place();
    OPEN.set(Some(open.clone()));
    open.window.show()?;
    Ok(open)
}

/// Frees the window and everything in it, once whatever is running now is done with it.
fn close() {
    Timer::single_shot(Duration::ZERO, || {
        if let Some(open) = OPEN.take() {
            open.stop_recording();
            let _ = open.window.hide();
        }
    });
}

impl Open {
    fn native(&self) -> Option<HWND> {
        match self.window.window().window_handle().window_handle().ok()?.as_raw() {
            RawWindowHandle::Win32(handle) => Some(handle.hwnd.get() as HWND),
            _ => None,
        }
    }

    /// In the middle of the monitor the cursor is on, and no bigger than it.
    fn place(&self) {
        let (mut info, mut dpi, mut dpi_y): (MONITORINFO, u32, u32) = (unsafe { zeroed() }, 96, 96);
        info.cbSize = size_of::<MONITORINFO>() as u32;
        unsafe {
            let mut cursor = POINT { x: 0, y: 0 };
            GetCursorPos(&mut cursor);
            let monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            GetMonitorInfoW(monitor, &mut info);
            GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &mut dpi, &mut dpi_y);
        }
        const TITLE_BAR: f32 = 32.0;
        let scale = dpi as f32 / 96.0;
        let area = info.rcWork;
        let (width, height) = ((area.right - area.left) as f32 / scale, (area.bottom - area.top) as f32 / scale - TITLE_BAR);
        self.window.set_available_width(width);
        self.window.set_available_height(height);
        let left = (width - self.window.get_content_width()).max(0.0) / 2.0 * scale;
        let top = (height - self.window.get_content_height()).max(0.0) / 2.0 * scale;
        self.window.window().set_position(PhysicalPosition::new(area.left + left as i32, area.top + top as i32));
    }

    fn style_title_bar(&self) {
        let Some(window) = self.native() else { return };
        let dark = self.window.get_dark();
        // Black like the rest of the window; Windows 10 ignores this and uses its own dark grey.
        const DEFAULT_COLOR: u32 = 0xFFFF_FFFF;
        let set = |attribute: i32, value: u32| unsafe {
            DwmSetWindowAttribute(window, attribute as _, (&raw const value).cast::<c_void>(), size_of::<u32>() as u32);
        };
        set(DWMWA_USE_IMMERSIVE_DARK_MODE as i32, dark.into());
        set(DWMWA_CAPTION_COLOR as i32, if dark { 0 } else { DEFAULT_COLOR });
    }

    /// Copies every setting into its control.
    fn refresh(&self) {
        let mut settings = self.settings.borrow().clone();
        self.window.set_prefs(to_prefs(&settings));
        self.window.set_start_with_windows(startup::is_on());
        let hotkeys = Row::ALL.map(|row| {
            let hotkey = *row.hotkey(&mut settings);
            HotkeyText { text: hotkey.display_text().into(), is_set: hotkey.is_set() }
        });
        self.window.set_hotkeys(ModelRc::new(VecModel::from(hotkeys.to_vec())));
    }

    fn hint(&self, text: &str, is_problem: bool) {
        self.window.set_hint(text.into());
        self.window.set_hint_is_problem(is_problem);
    }

    /// A control changed something.
    fn edited(&self) {
        from_prefs(&self.window.get_prefs(), &mut self.settings.borrow_mut());
        self.apply();
    }

    fn apply(&self) {
        // One setting can move another, such as a limit pushing the starting zoom.
        self.settings.borrow_mut().normalize();
        self.refresh();
        app::send(Command::Apply(self.settings.borrow().clone()));
    }

    fn start_recording(&self, row: Row) {
        self.stop_recording();
        app::send(Command::PauseHotkeys(true));
        // These only see what's meant for this window, before the window itself does.
        let hooks = unsafe {
            let thread = GetCurrentThreadId();
            [
                SetWindowsHookExW(WH_KEYBOARD, Some(keyboard_hook), null_mut(), thread),
                SetWindowsHookExW(WH_MOUSE, Some(mouse_hook), null_mut(), thread),
            ]
        };
        self.recording.replace(Some(Recording { row, waiting_for_release: None, hooks }));
        self.window.set_recording(row as i32);
        self.window.set_waiting(true);
        let removable = !row.required() && row.hotkey(&mut self.settings.borrow_mut()).is_set();
        let remove = if removable { ", Backspace removes it" } else { "" };
        self.hint(&format!("Press the new hotkey. Esc cancels{remove}. If nothing happens, another app is using it."), false);
    }

    fn stop_recording(&self) {
        let Some(recording) = self.recording.take() else { return };
        let answered = recording.waiting_for_release.is_some();
        drop(recording);
        self.window.set_recording(-1);
        self.window.set_waiting(false);
        app::send(Command::PauseHotkeys(false));
        if !answered {
            self.hint(DEFAULT_HINT, false);
        }
    }

    /// A key or mouse button while recording.
    fn key(&self, pressed: u8, down: bool, modifiers: u8) {
        let Some((row, waiting_for)) = self.recording.borrow().as_ref().map(|r| (r.row, r.waiting_for_release)) else { return };
        match waiting_for {
            Some(released) if !down && released == pressed => self.stop_recording(),
            Some(_) => {}
            // Print Screen only ever reports its release.
            None if !down && pressed == key::PRINT_SCREEN => {
                self.recorded(row, Hotkey::new(modifiers, pressed), pressed);
                self.stop_recording();
            }
            None if !down || is_modifier_key(pressed) => {}
            None if pressed == ESCAPE && modifiers == 0 => self.stop_recording(),
            None if matches!(pressed, BACKSPACE | DELETE) && modifiers == 0 => self.recorded(row, Hotkey::NONE, pressed),
            None => self.recorded(row, Hotkey::new(modifiers, pressed), pressed),
        }
    }

    fn recorded(&self, row: Row, hotkey: Hotkey, pressed: u8) {
        if let Some(recording) = self.recording.borrow_mut().as_mut() {
            recording.waiting_for_release = Some(pressed);
        }
        self.window.set_waiting(false);
        let problem = problem_with(hotkey, row, &self.settings.borrow(), app::is_hotkey_free);
        if let Some(problem) = problem {
            self.hint(&problem, true);
            return;
        }
        *row.hotkey(&mut self.settings.borrow_mut()) = hotkey;
        self.apply();
        let now = if hotkey.is_set() { format!("is now {}.", hotkey.display_text()) } else { "has no hotkey now.".into() };
        self.hint(&format!("{} {now}", row.name()), false);
    }
}

/// Handles a key once the hook is done, since Windows is in the middle of something when it calls that.
fn key_later(key: u8, down: bool) {
    let modifiers = app::held_modifiers();
    let _ = slint::invoke_from_event_loop(move || {
        if let Some(open) = current() {
            open.key(key, down, modifiers);
        }
    });
}

unsafe extern "system" fn keyboard_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code == HC_ACTION as i32 {
        let released = lparam as u32 >> 31 != 0;
        key_later(wparam as u8, !released);
        return 1; // The window doesn't see it, so it can't use it for navigation or menus.
    }
    unsafe { CallNextHookEx(null_mut(), code, wparam, lparam) }
}

unsafe extern "system" fn mouse_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    let message = wparam as u32;
    if code == HC_ACTION as i32 && matches!(message, WM_XBUTTONDOWN | WM_XBUTTONUP | WM_MBUTTONDOWN | WM_MBUTTONUP) {
        let data = unsafe { &*(lparam as *const MOUSEHOOKSTRUCTEX) }.mouseData >> 16;
        let button = match message {
            WM_MBUTTONDOWN | WM_MBUTTONUP => key::MIDDLE_BUTTON,
            _ if data == 1 => key::X_BUTTON_1,
            _ => key::X_BUTTON_2,
        };
        key_later(button, matches!(message, WM_XBUTTONDOWN | WM_MBUTTONDOWN));
        return 1;
    }
    unsafe { CallNextHookEx(null_mut(), code, wparam, lparam) }
}

fn high_contrast() -> bool {
    let mut info = HIGHCONTRASTW { cbSize: size_of::<HIGHCONTRASTW>() as u32, ..unsafe { zeroed() } };
    let ok = unsafe { SystemParametersInfoW(SPI_GETHIGHCONTRAST, info.cbSize, (&raw mut info).cast(), 0) };
    ok != 0 && info.dwFlags & HCF_HIGHCONTRASTON != 0
}

fn to_prefs(settings: &Settings) -> Prefs {
    Prefs {
        hold_to_zoom: settings.hold_to_zoom,
        start_zoom: settings.start_zoom as f32,
        remember_zoom: settings.remember_zoom,
        min_zoom: settings.min_zoom as f32,
        max_zoom: settings.max_zoom as f32,
        scroll_to_zoom: settings.scroll_to_zoom,
        scroll_step: settings.scroll_step as f32,
        smooth_zoom: settings.smooth_zoom,
        show_cursor: settings.show_cursor,
        spotlight: settings.spotlight,
        spotlight_radius: settings.spotlight_radius as f32,
        spotlight_edge: settings.spotlight_edge as f32,
        spotlight_darkness: settings.spotlight_darkness as f32,
    }
}

/// The hotkeys and the last zoom aren't in there, and stay as they are.
fn from_prefs(prefs: &Prefs, settings: &mut Settings) {
    settings.hold_to_zoom = prefs.hold_to_zoom;
    settings.start_zoom = prefs.start_zoom.into();
    settings.remember_zoom = prefs.remember_zoom;
    settings.min_zoom = prefs.min_zoom.into();
    settings.max_zoom = prefs.max_zoom.into();
    settings.scroll_to_zoom = prefs.scroll_to_zoom;
    settings.scroll_step = prefs.scroll_step.into();
    settings.smooth_zoom = prefs.smooth_zoom;
    settings.show_cursor = prefs.show_cursor;
    settings.spotlight = prefs.spotlight;
    settings.spotlight_radius = prefs.spotlight_radius.into();
    settings.spotlight_edge = prefs.spotlight_edge.into();
    settings.spotlight_darkness = prefs.spotlight_darkness.into();
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hotkey(text: &str) -> Hotkey {
        Hotkey::parse(text).unwrap()
    }

    #[test]
    fn prefs_survive_a_round_trip() {
        let before = Settings { start_zoom: 2.75, scroll_step: 35.0, spotlight: false, last_zoom: 3.0, ..Settings::default() };
        let mut after = Settings { last_zoom: 3.0, ..Settings::default() };
        from_prefs(&to_prefs(&before), &mut after);
        assert_eq!(after, before);
    }

    #[test]
    fn hotkeys_that_cannot_work_are_explained() {
        let settings = Settings { spotlight_hotkey: hotkey("F8"), ..Settings::default() };
        let problem = |text: &str, row, free: bool| problem_with(hotkey(text), row, &settings, |_| free);
        assert_eq!(problem("Ctrl+Alt+Z", Row::Zoom, true), None);
        assert_eq!(problem("PageUp", Row::ZoomIn, true), None);
        assert_eq!(problem("", Row::Spotlight, true), None);
        // Its own hotkey is registered, so it isn't free, but it's fine to keep.
        assert_eq!(problem("Alt+Q", Row::Zoom, false), None);
        assert!(problem("", Row::Zoom, true).unwrap().contains("needs a hotkey"));
        assert!(problem("PageUp", Row::Zoom, true).unwrap().contains("would stop working"));
        assert!(problem("F8", Row::ZoomIn, true).unwrap().contains("already uses F8"));
        assert!(problem("Ctrl+Alt+Z", Row::Zoom, false).unwrap().contains("another app"));
    }
}
