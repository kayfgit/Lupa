//! The app itself: hotkeys, mouse, zooming and the tray icon. All of it runs on the main thread, which
//! only ever waits for messages; the settings window has a thread of its own (see ui.rs), so drawing it
//! can't hold up the mouse.

use std::cell::RefCell;
use std::collections::HashMap;
use std::mem::zeroed;
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::sync::mpsc::{SyncSender, sync_channel};
use std::sync::{Mutex, PoisonError};
use std::thread::{self, Thread};
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::DwmFlush;
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    GetAsyncKeyState, MOD_NOREPEAT, RegisterHotKey, UnregisterHotKey, VK_CONTROL, VK_LWIN, VK_MENU, VK_RWIN, VK_SHIFT,
};
use windows_sys::Win32::UI::Magnification::{MagInitialize, MagSetFullscreenTransform, MagShowSystemCursor, MagUninitialize};
use windows_sys::Win32::UI::Shell::NIN_BALLOONUSERCLICK;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetCursorPos, GetMessageW,
    GetSystemMetrics, HHOOK, KillTimer, MB_ICONERROR, MSG, MSLLHOOKSTRUCT, MessageBoxW, PostMessageW, PostQuitMessage,
    RegisterClassW, RegisterWindowMessageW, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN,
    SetForegroundWindow, SetTimer, SetWindowsHookExW, TranslateMessage, UnhookWindowsHookEx, WH_MOUSE_LL, WM_CLOSE, WM_HOTKEY,
    WM_LBUTTONDBLCLK, WM_MBUTTONDOWN, WM_MBUTTONUP, WM_MOUSEMOVE, WM_MOUSEWHEEL, WM_RBUTTONUP, WM_TIMER, WM_XBUTTONDOWN,
    WM_XBUTTONUP, WNDCLASSW,
};
use windows_sys::core::w;

use lupa::hotkey::{ALT, CTRL, Hotkey, SHIFT, WIN, key};
use lupa::motion::{Motion, view_offset};
use lupa::settings::Settings;
use lupa::shade::Rect;

use super::spotlight::Spotlight;
use super::tray::{Tray, WM_TRAY};
use super::wide;
use crate::ui::{self, Kind};

/// The installer (installer\Lupa.iss) uses this to find a running copy, and so does a second copy.
pub const WINDOW_TITLE: *const u16 = w!("LupaMessageWindow");

/// Asks for one view update, however many times it's requested before that runs.
const WM_APP_UPDATE: u32 = 0x8001;
/// Sent by a second copy of Lupa before it exits.
pub const WM_APP_SHOW_SETTINGS: u32 = 0x8002;
/// A mouse button that's a hotkey went down (lParam 1) or up (0); wParam is the hotkey id.
const WM_APP_MOUSE_HOTKEY: u32 = 0x8003;
/// The wheel turned by wParam (120 per notch) while it changes the zoom.
const WM_APP_WHEEL: u32 = 0x8005;
/// There's something in COMMANDS.
const WM_APP_COMMAND: u32 = 0x8006;

// Hotkey ids. Registrations made for hold mode (see App::bindings) add HELD_OFFSET.
const ZOOM: i32 = 1;
const SPOTLIGHT: i32 = 2;
const ZOOM_IN: i32 = 3;
const ZOOM_OUT: i32 = 4;
const HELD_OFFSET: i32 = 10;
const TEST_ID: i32 = 99;

// Timer ids.
/// Checks whether the hotkey is still down in hold mode.
const HOLD_TIMER: usize = 1;
/// Windows reports a mouse move just before the cursor gets there, so the view would stop one step
/// short. This keeps checking until the cursor has been still for a few ticks; the first tick can come
/// before the cursor has moved.
const CATCH_UP_TIMER: usize = 2;
const SAVE_TIMER: usize = 3;
/// Tries again to get a zoom hotkey that another app has.
const RETRY_TIMER: usize = 4;
const STILL_TICKS_TO_STOP: u32 = 5;

/// What the settings window asks for, from its own thread.
pub enum Command {
    Apply(Settings),
    Reset,
    /// While it's waiting for a new hotkey, so that pressing the current one doesn't zoom.
    PauseHotkeys(bool),
    IsHotkeyFree(Hotkey, SyncSender<bool>),
}

static WINDOW: AtomicIsize = AtomicIsize::new(0);
static UPDATE_PENDING: AtomicBool = AtomicBool::new(false);
/// While true, a background thread asks for an update per screen refresh.
static ANIMATING: AtomicBool = AtomicBool::new(false);
static COMMANDS: Mutex<Vec<Command>> = Mutex::new(Vec::new());
/// Settings text waiting to be written.
static UNSAVED: Mutex<Option<String>> = Mutex::new(None);
/// Held while writing, so that writes happen in order.
static WRITING: Mutex<()> = Mutex::new(());

thread_local! {
    static APP: RefCell<Option<App>> = const { RefCell::new(None) };
    static MOUSE: RefCell<MouseRules> = const { RefCell::new(MouseRules { follow: false, wheel: false, hotkeys: Vec::new(), swallowed: 0 }) };
}

/// What the mouse hook should do. Kept apart from App: Windows can call the hook in the middle of
/// almost anything App does.
struct MouseRules {
    follow: bool,
    wheel: bool,
    hotkeys: Vec<(i32, Hotkey)>,
    /// Button whose press was used as a hotkey, so its release is hidden from other apps too.
    swallowed: u8,
}

fn window() -> HWND {
    WINDOW.load(Ordering::Relaxed) as HWND
}

fn post(message: u32, wparam: usize, lparam: isize) {
    unsafe { PostMessageW(window(), message, wparam, lparam) };
}

/// Mouse events can arrive far faster than the screen refreshes, so collapse them into one pending
/// update that runs after the hook returns.
fn request_update() {
    if !UPDATE_PENDING.swap(true, Ordering::AcqRel) {
        post(WM_APP_UPDATE, 0, 0);
    }
}

pub fn send(command: Command) {
    COMMANDS.lock().unwrap_or_else(PoisonError::into_inner).push(command);
    post(WM_APP_COMMAND, 0, 0);
}

/// Closes Lupa, from any thread.
pub fn exit() {
    post(WM_CLOSE, 0, 0);
}

/// For the settings window, before it switches to a new hotkey.
pub fn is_hotkey_free(hotkey: Hotkey) -> bool {
    let (reply, answer) = sync_channel(1);
    send(Command::IsHotkeyFree(hotkey, reply));
    answer.recv_timeout(Duration::from_secs(2)).unwrap_or(false)
}

fn is_down(key: u16) -> bool {
    unsafe { GetAsyncKeyState(key.into()) < 0 }
}

pub fn held_modifiers() -> u8 {
    let held = |down: bool, modifier: u8| if down { modifier } else { 0 };
    held(is_down(VK_MENU), ALT)
        | held(is_down(VK_CONTROL), CTRL)
        | held(is_down(VK_SHIFT), SHIFT)
        | held(is_down(VK_LWIN) || is_down(VK_RWIN), WIN)
}

fn cursor() -> (i32, i32) {
    let mut at = POINT { x: 0, y: 0 };
    unsafe { GetCursorPos(&mut at) };
    (at.x, at.y)
}

fn magnify(level: f64, x: i32, y: i32) {
    unsafe { MagSetFullscreenTransform(level as f32, x, y) };
}

struct App {
    settings: Settings,
    settings_path: PathBuf,
    /// Whether zoom mode is on. The view can still be moving back to 1x for a moment after it's off.
    zoomed: bool,
    // The spotlight has its own state while zoomed, so zooming in and out doesn't lose a spotlight that
    // was switched on by itself.
    spotlight_while_zoomed: bool,
    spotlight_alone: bool,
    motion: Motion,
    last_frame: Instant,
    /// Where the cursor was when the view was last updated.
    followed: (i32, i32),
    still_ticks: u32,
    cursor_hidden: bool,
    mouse_hook: HHOOK,
    registered: HashMap<i32, Hotkey>,
    hotkeys_paused: bool,
    hotkey_taken: bool,
    save_pending: bool,
    animator: Thread,
    spotlight: Spotlight,
    tray: Tray,
}

impl App {
    fn set_timer(on: bool, id: usize, milliseconds: u32) {
        unsafe {
            if on {
                SetTimer(window(), id, milliseconds, None)
            } else {
                KillTimer(window(), id) as usize
            };
        }
    }

    fn hotkey_pressed(&mut self, id: i32) {
        if self.hotkeys_paused {
            return;
        }
        match id {
            ZOOM if self.settings.hold_to_zoom => {
                self.start_zoom();
                // Mouse buttons report their own release through the hook.
                if !self.settings.zoom_hotkey.is_mouse() {
                    Self::set_timer(true, HOLD_TIMER, 15);
                }
            }
            ZOOM if self.zoomed => self.stop_zoom(),
            ZOOM => self.start_zoom(),
            SPOTLIGHT => {
                let on = if self.zoomed { &mut self.spotlight_while_zoomed } else { &mut self.spotlight_alone };
                *on = !*on;
                self.animate();
            }
            ZOOM_IN => self.change_zoom(1.0),
            ZOOM_OUT => self.change_zoom(-1.0),
            _ => {}
        }
    }

    fn start_zoom(&mut self) {
        if self.zoomed {
            return;
        }
        self.zoomed = true;
        self.motion.target_level = self.settings.initial_zoom();
        self.spotlight_while_zoomed = self.settings.spotlight || self.spotlight_alone;
        self.register_hotkeys();
        self.animate();
    }

    fn stop_zoom(&mut self) {
        Self::set_timer(false, HOLD_TIMER, 0);
        if !self.zoomed {
            return;
        }
        self.zoomed = false;
        if self.settings.last_zoom != self.motion.target_level {
            self.settings.last_zoom = self.motion.target_level;
            self.save_soon();
        }
        self.motion.target_level = 1.0;
        self.register_hotkeys();
        self.animate();
    }

    /// Zooming all the way out stays in zoom mode (the spotlight and wheel stay on) until the hotkey.
    fn change_zoom(&mut self, notches: f64) {
        if !self.zoomed {
            return;
        }
        self.motion.target_level = self.settings.clamp_zoom(self.motion.target_level * self.settings.step_factor().powf(notches));
        self.animate();
    }

    /// Starts moving towards the current targets, or jumps there if animations are off.
    fn animate(&mut self) {
        let spotlight = if self.zoomed { self.spotlight_while_zoomed } else { self.spotlight_alone };
        self.motion.target_opacity = if spotlight { 1.0 } else { 0.0 };
        self.hide_cursor(self.zoomed && !self.settings.show_cursor);
        self.update_mouse();
        if !self.settings.smooth_zoom {
            self.motion.finish();
        }
        if self.motion.moving() && !ANIMATING.load(Ordering::Acquire) {
            self.last_frame = Instant::now();
            ANIMATING.store(true, Ordering::Release);
            self.animator.unpark();
        }
        request_update();
    }

    /// Hides the cursor everywhere, not just over Lupa's own windows.
    fn hide_cursor(&mut self, hide: bool) {
        if hide != self.cursor_hidden && unsafe { MagShowSystemCursor((!hide).into()) } != 0 {
            self.cursor_hidden = hide;
        }
    }

    fn next_frame(&mut self) {
        if ANIMATING.load(Ordering::Acquire) {
            let now = Instant::now();
            // After a hiccup, continue the animation instead of skipping most of it.
            self.motion.step((now - self.last_frame).as_secs_f64().min(0.05));
            self.last_frame = now;
        }
        if !self.motion.moving() {
            ANIMATING.store(false, Ordering::Release);
        }
        self.update_view();
    }

    /// Pans the magnified view so it follows the cursor, then moves the spotlight onto it.
    fn update_view(&mut self) {
        let (x, y) = cursor();
        self.followed = (x, y);
        self.still_ticks = 0;
        let level = self.motion.level;

        // Hide the spotlight before unzooming so it never shows at the wrong size.
        if self.motion.opacity == 0.0 {
            self.spotlight.hide();
        }
        if level == 1.0 {
            magnify(1.0, 0, 0);
        } else {
            magnify(level, view_offset(x, level), view_offset(y, level));
        }
        if self.motion.opacity > 0.0 {
            let metric = |index| unsafe { GetSystemMetrics(index) };
            let (left, top) = (metric(SM_XVIRTUALSCREEN), metric(SM_YVIRTUALSCREEN));
            let screen = Rect { left, top, right: left + metric(SM_CXVIRTUALSCREEN), bottom: top + metric(SM_CYVIRTUALSCREEN) };
            self.spotlight.show((x, y), &self.motion, screen);
        }
        Self::set_timer(self.showing(), CATCH_UP_TIMER, 15);
        self.update_mouse();
    }

    fn catch_up(&mut self) {
        if cursor() != self.followed {
            self.update_view();
            return;
        }
        self.still_ticks += 1;
        if self.still_ticks >= STILL_TICKS_TO_STOP {
            Self::set_timer(false, CATCH_UP_TIMER, 0);
        }
    }

    /// Whether anything looks different from a normal screen.
    fn showing(&self) -> bool {
        self.motion.level != 1.0 || self.motion.opacity > 0.0
    }

    /// The mouse is only watched when there's something to do with it: following the cursor, or waiting
    /// for a mouse button that's a hotkey.
    fn update_mouse(&mut self) {
        let hotkeys: Vec<_> = if self.hotkeys_paused { Vec::new() } else { self.bindings() };
        let hotkeys: Vec<_> = hotkeys.into_iter().filter(|(_, hotkey)| hotkey.is_mouse()).collect();
        let needed = self.zoomed || self.motion.moving() || self.showing() || !hotkeys.is_empty();
        MOUSE.with_borrow_mut(|mouse| {
            mouse.follow = self.showing();
            mouse.wheel = self.zoomed && self.settings.scroll_to_zoom;
            mouse.hotkeys = hotkeys;
        });
        unsafe {
            if needed && self.mouse_hook.is_null() {
                self.mouse_hook = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_hook), GetModuleHandleW(null()), 0);
            } else if !needed && !self.mouse_hook.is_null() {
                UnhookWindowsHookEx(self.mouse_hook);
                self.mouse_hook = null_mut();
            }
        }
    }

    /// The hotkeys that should work right now, by id.
    fn bindings(&self) -> Vec<(i32, Hotkey)> {
        let settings = &self.settings;
        let mut bindings = vec![(ZOOM, settings.zoom_hotkey), (SPOTLIGHT, settings.spotlight_hotkey)];
        if self.zoomed {
            let while_zoomed = [(ZOOM_IN, settings.zoom_in_hotkey), (ZOOM_OUT, settings.zoom_out_hotkey)];
            bindings.extend(while_zoomed);
            // While the zoom hotkey is held its modifiers are down too: with Alt+Q held, Page Up is Alt+Page Up.
            let held = settings.zoom_hotkey.modifiers;
            if settings.hold_to_zoom && held != 0 {
                bindings.extend(
                    while_zoomed.map(|(id, hotkey)| (id + HELD_OFFSET, Hotkey::new(hotkey.modifiers | held, hotkey.key))),
                );
            }
        }
        bindings.retain(|(_, hotkey)| hotkey.is_set());
        bindings
    }

    /// Makes Windows send us exactly the hotkeys in bindings(). Mouse buttons go through the hook instead.
    fn register_hotkeys(&mut self) {
        let mut wanted: HashMap<i32, Hotkey> = HashMap::new();
        if !self.hotkeys_paused {
            wanted.extend(self.bindings().into_iter().filter(|(_, hotkey)| !hotkey.is_mouse()));
        }

        // Leave unchanged ones alone: this also runs while the zoom hotkey is still being pressed.
        self.registered.retain(|id, hotkey| {
            let keep = wanted.get(id) == Some(hotkey);
            if !keep {
                unsafe { UnregisterHotKey(window(), *id) };
            }
            keep
        });
        for (id, hotkey) in wanted {
            // Holding a zoom in/out key keeps zooming; the others act once per press.
            let repeats = id % HELD_OFFSET >= ZOOM_IN;
            if !self.registered.contains_key(&id) && register(id, hotkey, repeats) {
                self.registered.insert(id, hotkey);
            }
        }

        self.hotkey_taken = !self.hotkeys_paused && !self.settings.zoom_hotkey.is_mouse() && !self.registered.contains_key(&ZOOM);
        Self::set_timer(self.hotkey_taken, RETRY_TIMER, 5000);
    }

    fn hold_tick(&mut self) {
        let hotkey = self.settings.zoom_hotkey;
        if !is_down(hotkey.key.into()) || held_modifiers() & hotkey.modifiers != hotkey.modifiers {
            self.stop_zoom();
        }
    }

    fn run(&mut self, command: Command) {
        match command {
            Command::Apply(settings) => {
                // The settings window doesn't know about zooming that happened since it opened.
                self.change_settings(Settings { last_zoom: self.settings.last_zoom, ..settings });
            }
            Command::Reset => self.change_settings(Settings::default()),
            Command::PauseHotkeys(paused) => {
                self.hotkeys_paused = paused;
                self.register_hotkeys();
                self.update_mouse();
            }
            Command::IsHotkeyFree(hotkey, reply) => {
                let free = hotkey.is_mouse() || !hotkey.is_set() || {
                    let free = register(TEST_ID, hotkey, false);
                    if free {
                        unsafe { UnregisterHotKey(window(), TEST_ID) };
                    }
                    free
                };
                let _ = reply.send(free);
            }
        }
    }

    /// Puts changed settings into effect, including on a zoom that's on right now.
    fn change_settings(&mut self, settings: Settings) {
        self.settings = settings;
        self.settings.normalize();
        self.spotlight.set_look(&self.settings);
        if self.zoomed {
            self.motion.target_level = self.settings.clamp_zoom(self.motion.target_level);
            self.spotlight_while_zoomed = self.settings.spotlight || self.spotlight_alone;
        }
        self.register_hotkeys();
        self.tray.set_tip(tray_tip(&self.settings));
        self.animate();
        self.save_soon();
    }

    /// Dragging a slider changes a setting many times a second; write the file once it stops.
    fn save_soon(&mut self) {
        self.save_pending = true;
        Self::set_timer(true, SAVE_TIMER, 500);
    }

    /// Writes in the background: a virus scanner can hold a file up for over a second, and until this
    /// thread is back the mouse would be stuck too.
    fn save_in_background(&mut self) {
        Self::set_timer(false, SAVE_TIMER, 0);
        self.save_pending = false;
        *UNSAVED.lock().unwrap_or_else(PoisonError::into_inner) = Some(self.settings.serialize());
        let path = self.settings_path.clone();
        thread::spawn(move || write_unsaved(&path));
    }

    /// Undoes everything, for closing Lupa. Returns once the settings are written.
    fn close(mut self) {
        self.stop_zoom();
        self.hide_cursor(false);
        self.spotlight.hide();
        magnify(1.0, 0, 0);
        unsafe {
            if !self.mouse_hook.is_null() {
                UnhookWindowsHookEx(self.mouse_hook);
            }
            for id in self.registered.keys() {
                UnregisterHotKey(window(), *id);
            }
            MagUninitialize();
        }
        if self.save_pending {
            *UNSAVED.lock().unwrap_or_else(PoisonError::into_inner) = Some(self.settings.serialize());
        }
        write_unsaved(&self.settings_path);
    }
}

fn register(id: i32, hotkey: Hotkey, repeats: bool) -> bool {
    let flags = u32::from(hotkey.modifiers) | if repeats { 0 } else { MOD_NOREPEAT };
    unsafe { RegisterHotKey(window(), id, flags, hotkey.key.into()) != 0 }
}

fn write_unsaved(path: &std::path::Path) {
    let _writing = WRITING.lock().unwrap_or_else(PoisonError::into_inner);
    let text = UNSAVED.lock().unwrap_or_else(PoisonError::into_inner).take();
    if let Some(text) = text {
        // If it can't be written, the settings still apply until Lupa closes.
        let _ = Settings::write(path, &text);
    }
}

fn how_to_zoom(settings: &Settings) -> String {
    let how = if settings.hold_to_zoom { "Hold" } else { "Press" };
    format!("{how} {} to zoom", settings.zoom_hotkey.display_text())
}

fn tray_tip(settings: &Settings) -> String {
    format!("Lupa ({})", how_to_zoom(settings))
}

/// Runs in the background, asking for a frame per screen refresh while something is moving.
fn animation_loop() {
    loop {
        while !ANIMATING.load(Ordering::Acquire) {
            thread::park();
        }
        // Returns at the next screen refresh, or fails right away if composition is unavailable.
        if unsafe { DwmFlush() } < 0 {
            thread::sleep(Duration::from_millis(8));
        }
        request_update();
    }
}

unsafe extern "system" fn mouse_hook(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        let info = unsafe { &*(lparam as *const MSLLHOOKSTRUCT) };
        if handle_mouse(wparam as u32, (info.mouseData >> 16) as u16) {
            return 1; // Other apps won't see it.
        }
    }
    unsafe { CallNextHookEx(null_mut(), code, wparam, lparam) }
}

/// Returns true if other apps shouldn't see this. `data` is the wheel's movement or the extra button.
fn handle_mouse(message: u32, data: u16) -> bool {
    MOUSE.with_borrow_mut(|mouse| match message {
        WM_MOUSEMOVE => {
            if mouse.follow {
                request_update();
            }
            false
        }
        WM_MOUSEWHEEL if mouse.wheel => {
            post(WM_APP_WHEEL, data.into(), 0);
            true
        }
        WM_XBUTTONDOWN | WM_XBUTTONUP | WM_MBUTTONDOWN | WM_MBUTTONUP => {
            let button = match (message, data) {
                (WM_MBUTTONDOWN | WM_MBUTTONUP, _) => key::MIDDLE_BUTTON,
                (_, 1) => key::X_BUTTON_1,
                _ => key::X_BUTTON_2,
            };
            if matches!(message, WM_XBUTTONUP | WM_MBUTTONUP) {
                if button != mouse.swallowed {
                    return false;
                }
                mouse.swallowed = 0;
                post(WM_APP_MOUSE_HOTKEY, button.into(), 0);
                return true;
            }
            let pressed = Hotkey::new(held_modifiers(), button);
            let Some((id, _)) = mouse.hotkeys.iter().find(|(_, hotkey)| *hotkey == pressed) else { return false };
            mouse.swallowed = button;
            post(WM_APP_MOUSE_HOTKEY, *id as usize, 1);
            true
        }
        _ => false,
    })
}

/// Runs `action` on the app, unless it's closing or this is a message that came in the middle of
/// something else it was doing. Returns whether it ran.
fn with_app(action: impl FnOnce(&mut App)) -> bool {
    APP.with(|app| match app.try_borrow_mut() {
        Ok(mut app) => app.as_mut().map(action).is_some(),
        Err(_) => false,
    })
}

/// Windows only allows this right after a click on the icon, and by the time a new window is ready that
/// has passed. Once Lupa is in front, its own windows can take over from each other.
fn come_to_front() {
    unsafe { SetForegroundWindow(window()) };
}

fn show_settings() {
    with_app(|app| ui::show(Kind::Settings, app.settings.clone(), app.hotkey_taken));
}

unsafe extern "system" fn window_proc(window: HWND, message: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match message {
        WM_HOTKEY => _ = with_app(|app| app.hotkey_pressed(wparam as i32 % HELD_OFFSET)),
        WM_APP_MOUSE_HOTKEY if lparam != 0 => _ = with_app(|app| app.hotkey_pressed(wparam as i32 % HELD_OFFSET)),
        WM_APP_MOUSE_HOTKEY => {
            // Only the zoom hotkey cares about being released, and only in hold mode.
            with_app(|app| {
                if app.settings.hold_to_zoom && usize::from(app.settings.zoom_hotkey.key) == wparam {
                    app.stop_zoom();
                }
            });
        }
        // One wheel notch is 120 units; touchpads send smaller steps.
        WM_APP_WHEEL => _ = with_app(|app| app.change_zoom(f64::from(wparam as u16 as i16) / 120.0)),
        WM_APP_UPDATE => {
            UPDATE_PENDING.store(false, Ordering::Release);
            with_app(App::next_frame);
        }
        WM_APP_COMMAND => {
            let commands = std::mem::take(&mut *COMMANDS.lock().unwrap_or_else(PoisonError::into_inner));
            with_app(|app| commands.into_iter().for_each(|command| app.run(command)));
        }
        WM_TIMER => {
            with_app(|app| match wparam {
                HOLD_TIMER => app.hold_tick(),
                CATCH_UP_TIMER => app.catch_up(),
                SAVE_TIMER => app.save_in_background(),
                RETRY_TIMER => app.register_hotkeys(),
                _ => {}
            });
        }
        WM_APP_SHOW_SETTINGS => show_settings(),
        WM_TRAY => match lparam as u32 {
            WM_LBUTTONDBLCLK | NIN_BALLOONUSERCLICK => {
                come_to_front();
                show_settings();
            }
            WM_RBUTTONUP => {
                come_to_front();
                _ = with_app(|app| ui::show(Kind::Panel(app.tray.position()), app.settings.clone(), app.hotkey_taken))
            }
            _ => {}
        },
        // Sent by the installer and uninstaller; exit through the normal path so zoom is undone.
        WM_CLOSE => unsafe { PostQuitMessage(0) },
        _ if message == taskbar_created() => _ = with_app(|app| app.tray.add()),
        _ => return unsafe { DefWindowProcW(window, message, wparam, lparam) },
    }
    0
}

/// Sent to every window when the taskbar starts, such as after Explorer crashed.
fn taskbar_created() -> u32 {
    static MESSAGE: std::sync::OnceLock<u32> = std::sync::OnceLock::new();
    *MESSAGE.get_or_init(|| unsafe { RegisterWindowMessageW(w!("TaskbarCreated")) })
}

fn create_window() -> HWND {
    unsafe {
        let instance = GetModuleHandleW(null());
        let class = WNDCLASSW { lpfnWndProc: Some(window_proc), hInstance: instance, lpszClassName: w!("Lupa"), ..zeroed() };
        RegisterClassW(&class);
        CreateWindowExW(0, class.lpszClassName, WINDOW_TITLE, 0, 0, 0, 0, 0, null_mut(), null_mut(), instance, null())
    }
}

/// Runs Lupa until it's closed. With `quiet`, nothing pops up unless the user has to do something.
pub fn run(quiet: bool) {
    if unsafe { MagInitialize() } == 0 {
        let text = wide("Failed to initialize the Windows Magnification API.");
        unsafe { MessageBoxW(null_mut(), text.as_ptr(), w!("Lupa"), MB_ICONERROR) };
        return;
    }
    let exe_folder = std::env::current_exe().ok().and_then(|exe| exe.parent().map(PathBuf::from)).unwrap_or_default();
    let user_folder = std::env::var_os("APPDATA").map(PathBuf::from).unwrap_or_default();
    let settings_path = Settings::find_path(&exe_folder, &user_folder);
    let settings = Settings::load(&settings_path);

    WINDOW.store(create_window() as isize, Ordering::Relaxed);
    let animator = thread::Builder::new().name("animation".into()).spawn(animation_loop).expect("a thread should start");
    let app = App {
        spotlight: Spotlight::new(&settings),
        tray: Tray::new(window(), tray_tip(&settings)),
        settings,
        settings_path,
        zoomed: false,
        spotlight_while_zoomed: false,
        spotlight_alone: false,
        motion: Motion::default(),
        last_frame: Instant::now(),
        followed: (0, 0),
        still_ticks: 0,
        cursor_hidden: false,
        mouse_hook: null_mut(),
        registered: HashMap::new(),
        hotkeys_paused: false,
        hotkey_taken: false,
        save_pending: false,
        animator: animator.thread().clone(),
    };
    APP.set(Some(app));

    // Windows loads its magnifier the first time a thread really zooms, which takes about half a second.
    // Get that over with now, with a zoom too small to see, so the first real one is instant.
    magnify(1.0001, 0, 0);
    magnify(1.0, 0, 0);

    let mut taken = false;
    with_app(|app| {
        app.register_hotkeys();
        app.update_mouse();
        taken = app.hotkey_taken;
        let hotkey = app.settings.zoom_hotkey.display_text();
        if taken && quiet {
            app.tray.notify(
                &format!("{hotkey} is used by another app"),
                "Click here to choose a different hotkey for Lupa.",
                true,
            );
        } else if !quiet && !taken {
            let how = how_to_zoom(&app.settings);
            app.tray.notify(
                "Lupa is running",
                &format!("{how} in around your cursor. Click here to change the hotkey and other settings."),
                false,
            );
        }
    });
    if taken && !quiet {
        show_settings();
    }

    let mut message: MSG = unsafe { zeroed() };
    unsafe {
        while GetMessageW(&mut message, null_mut(), 0, 0) > 0 {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }

    if let Some(app) = APP.take() {
        app.close();
    }
    unsafe { DestroyWindow(window()) };
}
