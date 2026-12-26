//! The settings window, and the panel with the most used ones that opens from the tray icon. They have a
//! thread of their own, started the first time one is opened. Changes apply right away, so there's nothing
//! to save or cancel.

use std::cell::{Cell, RefCell};
use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::ptr::null_mut;
use std::rc::Rc;
use std::sync::OnceLock;
use std::thread;
use std::time::Duration;

use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use slint::winit_030::winit::platform::windows::WindowAttributesExtWindows;
use slint::{CloseRequestResponse, ComponentHandle, ModelRc, PhysicalPosition, Timer, TimerMode, VecModel};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::{
    DWMWA_BORDER_COLOR, DWMWA_CAPTION_COLOR, DWMWA_USE_IMMERSIVE_DARK_MODE, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND,
    DwmSetWindowAttribute,
};
use windows_sys::Win32::Graphics::Gdi::{GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromPoint};
use windows_sys::Win32::System::Threading::GetCurrentThreadId;
use windows_sys::Win32::UI::Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW};
use windows_sys::Win32::UI::HiDpi::{GetDpiForMonitor, MDT_EFFECTIVE_DPI};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, GetCursorPos, GetForegroundWindow, HC_ACTION, HHOOK, IsWindowVisible, MOUSEHOOKSTRUCTEX, SPI_GETHIGHCONTRAST,
    SetForegroundWindow, SetWindowsHookExW, SystemParametersInfoW, UnhookWindowsHookEx, WH_KEYBOARD, WH_MOUSE, WM_MBUTTONDOWN,
    WM_MBUTTONUP, WM_XBUTTONDOWN, WM_XBUTTONUP,
};

use lupa::hotkey::{Hotkey, is_modifier_key, key};
use lupa::settings::Settings;

use crate::win::app::{self, Command};
use crate::win::startup;

slint::include_modules!();

/// What panel.slint calls its window.
const PANEL_TITLE: &str = "Lupa";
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

/// Which window to open. The panel needs to know where the tray icon is.
#[derive(Clone, Copy)]
pub enum Kind {
    Settings,
    Panel((i32, i32)),
}

enum View {
    Settings(SettingsWindow),
    Panel(TrayPanel),
}

/// Calls the same function on whichever window it is.
macro_rules! either {
    ($view:expr, $window:ident => $call:expr) => {
        match $view {
            View::Settings($window) => $call,
            View::Panel($window) => $call,
        }
    };
}

struct Open {
    view: View,
    settings: RefCell<Settings>,
    recording: RefCell<Option<Recording>>,
    /// Whether the panel has been in front yet; from then on it closes when something else is.
    was_in_front: Cell<bool>,
    watch: Timer,
}

type Slot = RefCell<Option<Rc<Open>>>;

thread_local! {
    static SETTINGS: Slot = const { RefCell::new(None) };
    static PANEL: Slot = const { RefCell::new(None) };
}

impl Kind {
    fn slot(self) -> &'static thread::LocalKey<Slot> {
        match self {
            Self::Settings => &SETTINGS,
            Self::Panel(_) => &PANEL,
        }
    }

    fn current(self) -> Option<Rc<Open>> {
        self.slot().with_borrow(Clone::clone)
    }

    fn default_hint(self) -> &'static str {
        match self {
            Self::Settings => "Click a hotkey to change it. Extra mouse buttons work too.",
            Self::Panel(_) => "Click the hotkey to change it.",
        }
    }
}

/// Opens a window, or brings it to the front. `hotkey_taken` is whether another app has the zoom hotkey.
pub fn show(kind: Kind, settings: Settings, hotkey_taken: bool) {
    static STARTED: OnceLock<()> = OnceLock::new();
    let mut request = Some(move || open(kind, settings, hotkey_taken));
    STARTED.get_or_init(|| {
        let first = request.take();
        // Waits for the thread to be ready, so that a second request can't get there too early.
        let (ready, is_ready) = std::sync::mpsc::channel();
        let run = move || {
            let selected = slint::BackendSelector::new()
                .backend_name("winit".into())
                .renderer_name("software".into())
                .with_winit_window_attributes_hook(|window| {
                    if window.title == PANEL_TITLE {
                        window.with_skip_taskbar(true).with_undecorated_shadow(true)
                    } else {
                        window
                    }
                })
                .select();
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

fn open(kind: Kind, settings: Settings, hotkey_taken: bool) {
    let open = match kind.current() {
        Some(open) => {
            open.settings.replace(settings);
            // Clicking the tray icon took the panel out of front; that's no reason to close it now.
            open.was_in_front.set(false);
            open
        }
        None => match create(kind, settings) {
            Ok(open) => open,
            Err(_) => return,
        },
    };
    open.refresh();
    open.window().set_minimized(false);
    if hotkey_taken {
        let hotkey = open.settings.borrow().zoom_hotkey.display_text();
        open.hint(&format!("{hotkey} is used by another app, so it doesn't zoom. Click it to choose a different one."), true);
    }
    bring_to_front(open, kind, 0);
}

/// The real window exists only some time after it's asked for, longer on a slow PC, so this keeps trying
/// until it's in front. The panel depends on that: it closes when it stops being in front.
fn bring_to_front(open: Rc<Open>, kind: Kind, tries: u32) {
    const MOST_TRIES: u32 = 50;
    Timer::single_shot(Duration::from_millis(if tries == 0 { 0 } else { 20 }), move || {
        if !kind.current().is_some_and(|current| Rc::ptr_eq(&current, &open)) {
            return; // Closed in the meantime.
        }
        // It may have been in front already, and then the user went elsewhere.
        if tries > 0 && open.was_in_front.get() {
            return;
        }
        let in_front = open.native().is_some_and(|window| {
            open.style_frame();
            unsafe {
                SetForegroundWindow(window);
                IsWindowVisible(window) != 0 && GetForegroundWindow() == window
            }
        });
        if !in_front && tries < MOST_TRIES {
            bring_to_front(open, kind, tries + 1);
        }
    });
}

fn create(kind: Kind, settings: Settings) -> Result<Rc<Open>, slint::PlatformError> {
    let view = match kind {
        Kind::Settings => View::Settings(SettingsWindow::new()?),
        Kind::Panel(_) => View::Panel(TrayPanel::new()?),
    };
    either!(&view, window => window.global::<Theme>().set_contrast(high_contrast()));
    let open = Rc::new(Open {
        view,
        settings: RefCell::new(settings),
        recording: RefCell::new(None),
        was_in_front: Cell::new(false),
        watch: Timer::default(),
    });
    open.hint(kind.default_hint(), false);
    open.connect(kind);
    open.window().on_close_requested(move || {
        close(kind);
        CloseRequestResponse::HideWindow
    });

    open.place(kind);
    kind.slot().set(Some(open.clone()));
    either!(&open.view, window => window.show())?;
    if matches!(kind, Kind::Panel(_)) {
        let check = move || {
            if let Some(open) = kind.current() {
                let in_front = open.native() == Some(unsafe { GetForegroundWindow() });
                if open.was_in_front.replace(in_front) && !in_front {
                    close(kind);
                }
            }
        };
        open.watch.start(TimerMode::Repeated, Duration::from_millis(50), check);
    }
    Ok(open)
}

/// Frees the window and everything in it, once whatever is running now is done with it.
fn close(kind: Kind) {
    Timer::single_shot(Duration::ZERO, move || {
        if let Some(open) = kind.slot().take() {
            open.stop_recording();
            let _ = either!(&open.view, window => window.hide());
        }
    });
}

impl Open {
    fn state(&self) -> State<'_> {
        either!(&self.view, window => window.global::<State>())
    }

    fn window(&self) -> &slint::Window {
        either!(&self.view, window => window.window())
    }

    fn kind(&self) -> Kind {
        match self.view {
            View::Settings(_) => Kind::Settings,
            View::Panel(_) => Kind::Panel((0, 0)),
        }
    }

    /// Each callback finds the open window by itself, so none of them keeps it alive.
    fn connect(&self, kind: Kind) {
        let with = |action: fn(&Self)| move || _ = kind.current().map(|open| action(&open));
        let state = self.state();
        state.on_edited(with(Self::edited));
        state.on_mode_changed(with(|open| {
            let hold = open.settings.borrow().hold_to_zoom;
            open.hint(
                if hold {
                    "Zoom stays on only while you hold the hotkey."
                } else {
                    "Press the hotkey to zoom, and again to stop."
                },
                false,
            );
        }));
        state.on_startup_changed(startup::set);
        state.on_reset(with(|open| {
            open.settings.replace(Settings::default());
            app::send(Command::Reset);
            open.hint(open.kind().default_hint(), false);
            open.refresh_all();
        }));
        state.on_record(move |row| {
            if let (Some(open), Some(row)) = (kind.current(), usize::try_from(row).ok().and_then(|row| Row::ALL.get(row))) {
                open.start_recording(*row);
            }
        });
        state.on_cancel_recording(with(Self::stop_recording));
        state.on_theme_changed(with(Self::style_frame));
        state.on_dismiss(move || close(kind));
        state.on_open_settings(with(|panel| {
            open(Kind::Settings, panel.settings.borrow().clone(), false);
            close(Kind::Panel((0, 0)));
        }));
        state.on_exit(app::exit);
    }

    fn native(&self) -> Option<HWND> {
        match self.window().window_handle().window_handle().ok()?.as_raw() {
            RawWindowHandle::Win32(handle) => Some(handle.hwnd.get() as HWND),
            _ => None,
        }
    }

    /// The settings go in the middle of the monitor the cursor is on, and are no bigger than it. The panel
    /// goes next to the tray icon.
    fn place(&self, kind: Kind) {
        let (mut info, mut dpi, mut dpi_y): (MONITORINFO, u32, u32) = (unsafe { zeroed() }, 96, 96);
        info.cbSize = size_of::<MONITORINFO>() as u32;
        let mut at = POINT { x: 0, y: 0 };
        unsafe {
            match kind {
                Kind::Settings => _ = GetCursorPos(&mut at),
                Kind::Panel((x, y)) => at = POINT { x, y },
            }
            let monitor = MonitorFromPoint(at, MONITOR_DEFAULTTONEAREST);
            GetMonitorInfoW(monitor, &mut info);
            GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &mut dpi, &mut dpi_y);
        }
        const TITLE_BAR: f32 = 32.0;
        let scale = dpi as f32 / 96.0;
        let area = info.rcWork;
        let position = match &self.view {
            View::Settings(window) => {
                let width = (area.right - area.left) as f32 / scale;
                let height = (area.bottom - area.top) as f32 / scale - TITLE_BAR;
                self.state().set_available_width(width);
                self.state().set_available_height(height);
                let left = (width - window.get_content_width()).max(0.0) / 2.0 * scale;
                let top = (height - window.get_content_height()).max(0.0) / 2.0 * scale;
                (area.left + left as i32, area.top + top as i32)
            }
            View::Panel(window) => {
                let size = ((window.get_content_width() * scale) as i32, (window.get_content_height() * scale) as i32);
                beside((at.x, at.y), size, (area.left, area.top, area.right, area.bottom), (12.0 * scale) as i32)
            }
        };
        self.window().set_position(PhysicalPosition::new(position.0, position.1));
    }

    fn style_frame(&self) {
        let Some(window) = self.native() else { return };
        let dark = either!(&self.view, window => window.global::<Theme>().get_dark());
        // Black like the rest of the window; Windows 10 ignores this and uses its own dark grey.
        const DEFAULT_COLOR: u32 = 0xFFFF_FFFF;
        let set = |attribute: i32, value: u32| unsafe {
            DwmSetWindowAttribute(window, attribute as u32, (&raw const value).cast::<c_void>(), size_of::<u32>() as u32);
        };
        set(DWMWA_USE_IMMERSIVE_DARK_MODE, dark.into());
        set(DWMWA_CAPTION_COLOR, if dark { 0 } else { DEFAULT_COLOR });
        if matches!(self.view, View::Panel(_)) {
            set(DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND as u32);
            set(DWMWA_BORDER_COLOR, if dark { 0x33_3333 } else { DEFAULT_COLOR });
        }
    }

    /// Copies every setting into its control.
    fn refresh(&self) {
        let mut settings = self.settings.borrow().clone();
        self.state().set_prefs(to_prefs(&settings));
        self.state().set_start_with_windows(startup::is_on());
        let hotkeys = Row::ALL.map(|row| {
            let hotkey = *row.hotkey(&mut settings);
            HotkeyText { text: hotkey.display_text().into(), is_set: hotkey.is_set() }
        });
        self.state().set_hotkeys(ModelRc::new(VecModel::from(hotkeys.to_vec())));
    }

    /// The other window may be open too, and should show the same.
    fn refresh_all(&self) {
        self.refresh();
        let other = match self.view {
            View::Settings(_) => PANEL.with_borrow(Clone::clone),
            View::Panel(_) => SETTINGS.with_borrow(Clone::clone),
        };
        if let Some(other) = other {
            other.settings.replace(self.settings.borrow().clone());
            other.refresh();
        }
    }

    fn hint(&self, text: &str, is_problem: bool) {
        self.state().set_hint(text.into());
        self.state().set_hint_is_problem(is_problem);
    }

    /// A control changed something.
    fn edited(&self) {
        from_prefs(&self.state().get_prefs(), &mut self.settings.borrow_mut());
        self.apply();
    }

    fn apply(&self) {
        // One setting can move another, such as a limit pushing the starting zoom.
        self.settings.borrow_mut().normalize();
        self.refresh_all();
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
        self.state().set_recording(row as i32);
        self.state().set_waiting(true);
        let removable = !row.required() && row.hotkey(&mut self.settings.borrow_mut()).is_set();
        let remove = if removable { ", Backspace removes it" } else { "" };
        self.hint(&format!("Press the new hotkey. Esc cancels{remove}. If nothing happens, another app is using it."), false);
    }

    fn stop_recording(&self) {
        let Some(recording) = self.recording.take() else { return };
        let answered = recording.waiting_for_release.is_some();
        drop(recording);
        self.state().set_recording(-1);
        self.state().set_waiting(false);
        app::send(Command::PauseHotkeys(false));
        if !answered {
            self.hint(self.kind().default_hint(), false);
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
        self.state().set_waiting(false);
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

/// Where a window of this size goes to be right next to a point near the edge of the screen, but inside `area`
/// (left, top, right, bottom).
fn beside(
    (x, y): (i32, i32),
    (width, height): (i32, i32),
    (left, top, right, bottom): (i32, i32, i32, i32),
    gap: i32,
) -> (i32, i32) {
    let below_middle = y > i32::midpoint(top, bottom);
    let wanted = (x - width / 2, if below_middle { y - gap - height } else { y + gap });
    let within = |wanted: i32, from: i32, to: i32| wanted.min(to - gap).max(from + gap);
    (within(wanted.0, left, right - width), within(wanted.1, top, bottom - height))
}

/// Handles a key once the hook is done, since Windows is in the middle of something when it calls that.
fn key_later(key: u8, down: bool) {
    let modifiers = app::held_modifiers();
    let _ = slint::invoke_from_event_loop(move || {
        for slot in [&SETTINGS, &PANEL] {
            // Does nothing unless that window is the one recording.
            if let Some(open) = slot.with_borrow(Clone::clone) {
                open.key(key, down, modifiers);
            }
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
    use std::time::Instant;

    use slint::platform::software_renderer::{MinimalSoftwareWindow, RepaintBufferType};
    use slint::platform::{Platform, PointerEventButton, WindowAdapter, WindowEvent};
    use slint::{LogicalPosition, PhysicalSize, Rgb8Pixel};

    use super::*;

    thread_local! {
        static DRAWN: RefCell<Option<Rc<MinimalSoftwareWindow>>> = const { RefCell::new(None) };
    }

    /// Windows that are only drawn in memory. Slint keeps this per thread, and so per test.
    struct Headless(Instant);

    impl Platform for Headless {
        fn create_window_adapter(&self) -> Result<Rc<dyn WindowAdapter>, slint::PlatformError> {
            let window = MinimalSoftwareWindow::new(RepaintBufferType::NewBuffer);
            DRAWN.set(Some(window.clone()));
            Ok(window)
        }

        fn duration_since_start(&self) -> Duration {
            self.0.elapsed()
        }
    }

    fn headless(kind: Kind, settings: Settings, dark: bool, scale: f32) -> (Rc<Open>, Rc<MinimalSoftwareWindow>) {
        let _ = slint::platform::set_platform(Box::new(Headless(Instant::now())));
        let view = match kind {
            Kind::Settings => View::Settings(SettingsWindow::new().unwrap()),
            Kind::Panel(_) => View::Panel(TrayPanel::new().unwrap()),
        };
        either!(&view, window => window.global::<Theme>().set_dark(dark));
        let (recording, was_in_front, watch) = (RefCell::new(None), Cell::new(false), Timer::default());
        let open = Rc::new(Open { view, settings: RefCell::new(settings), recording, was_in_front, watch });
        open.hint(kind.default_hint(), false);
        open.connect(kind);
        open.refresh();
        kind.slot().set(Some(open.clone()));
        let drawn = DRAWN.take().unwrap();
        drawn.dispatch_event(WindowEvent::ScaleFactorChanged { scale_factor: scale });
        either!(&open.view, window => window.show()).unwrap();
        let size = either!(&open.view, window => (window.get_content_width(), window.get_content_height()));
        drawn.set_size(PhysicalSize::new((size.0 * scale).round() as u32, (size.1 * scale).round() as u32));
        (open, drawn)
    }

    fn click(window: &slint::Window, x: f32, y: f32) {
        let (position, button) = (LogicalPosition::new(x, y), PointerEventButton::Left);
        window.dispatch_event(WindowEvent::PointerMoved { position });
        window.dispatch_event(WindowEvent::PointerPressed { position, button });
        window.dispatch_event(WindowEvent::PointerReleased { position, button });
    }

    #[test]
    fn switches_and_sliders_change_their_setting() {
        let (open, drawn) = headless(Kind::Settings, Settings { smooth_zoom: true, ..Settings::default() }, true, 1.0);
        click(&drawn, 811.0, 332.0);
        assert!(!open.settings.borrow().smooth_zoom);
        click(&drawn, 364.0, 122.0);
        assert!(open.settings.borrow().hold_to_zoom);
        // The middle of a slider from 1x to 20x is 4.47x, so that every part of it zooms equally much.
        click(&drawn, 701.0, 79.0);
        assert_eq!(open.settings.borrow().start_zoom, 4.5);
        // Lowering the largest zoom below that takes the starting zoom with it.
        click(&drawn, 630.0, 205.0);
        let settings = open.settings.borrow();
        assert_eq!((settings.max_zoom, settings.start_zoom), (2.0, 2.0));
        assert_eq!(open.state().get_prefs().start_zoom, 2.0);
    }

    #[test]
    fn both_windows_show_the_same() {
        let (settings, _) = headless(Kind::Settings, Settings::default(), true, 1.0);
        let (panel, drawn) = headless(Kind::Panel((0, 0)), Settings::default(), true, 1.0);
        click(&drawn, 367.0, 155.0);
        assert!(!panel.settings.borrow().spotlight);
        assert!(!settings.settings.borrow().spotlight && !settings.state().get_prefs().spotlight);
    }

    #[test]
    fn settings_fit_on_a_small_screen() {
        let (open, _) = headless(Kind::Settings, Settings::default(), true, 1.0);
        let View::Settings(window) = &open.view else { unreachable!() };
        let (width, height) = (window.get_content_width(), window.get_content_height());
        assert!(width < 1000.0 && height < 700.0, "{width}x{height} is too big for most screens");
        open.state().set_available_width(700.0);
        open.state().set_available_height(400.0);
        assert_eq!((window.get_window_width(), window.get_window_height()), (700.0, 400.0));
    }

    /// Run `cargo test -- --ignored pictures` after changing how the windows look.
    #[test]
    #[ignore = "draws docs\\*.png"]
    fn pictures_for_the_readme() {
        const SCALE: f32 = 1.5;
        for (kind, name) in [(Kind::Settings, "settings"), (Kind::Panel((0, 0)), "panel")] {
            for (dark, theme) in [(true, "dark"), (false, "light")] {
                let (open, drawn) = headless(kind, Settings { smooth_zoom: true, ..Settings::default() }, dark, SCALE);
                open.state().set_start_with_windows(true);
                let size = drawn.size();
                let mut pixels = vec![Rgb8Pixel::default(); (size.width * size.height) as usize];
                // Switches start out moving to where they belong; the second time they're there.
                for wait in [0, 400] {
                    thread::sleep(Duration::from_millis(wait));
                    slint::platform::update_timers_and_animations();
                    drawn.request_redraw();
                    drawn.draw_if_needed(|renderer| _ = renderer.render(&mut pixels, size.width as usize));
                }
                let file = std::fs::File::create(format!("docs/{name}-{theme}.png")).unwrap();
                let mut picture = png::Encoder::new(file, size.width, size.height);
                picture.set_color(png::ColorType::Rgb);
                picture.set_compression(png::Compression::High);
                let bytes: Vec<u8> = pixels.iter().flat_map(|p| [p.r, p.g, p.b]).collect();
                picture.write_header().unwrap().write_image_data(&bytes).unwrap();
            }
        }
    }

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
    fn panel_opens_beside_the_tray_icon_and_stays_on_screen() {
        // A 1920x1080 screen with the taskbar at the bottom, then at the top, then a monitor to the left.
        assert_eq!(beside((1700, 1060), (400, 380), (0, 0, 1920, 1032), 12), (1500, 640));
        assert_eq!(beside((1900, 1060), (400, 380), (0, 0, 1920, 1032), 12), (1508, 640));
        assert_eq!(beside((1700, 20), (400, 380), (0, 48, 1920, 1080), 12), (1500, 60));
        assert_eq!(beside((-100, 1060), (400, 380), (-1920, 0, 0, 1032), 12), (-412, 640));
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
