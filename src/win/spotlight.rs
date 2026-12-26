//! Dims everything except a circle around the cursor, using click-through, always-on-top windows.
//! Fullscreen magnification scales these windows along with everything else, so they are sized and
//! positioned in unmagnified desktop coordinates, shrunk by the zoom level to look right on screen.
//!
//! Only the circle is a picture. Around it are four plain black windows, which Windows makes see-through
//! by itself. All of this happens on the thread the mouse waits for, so it has to be quick: after the
//! first time, zooming and following the cursor only move the windows and redraw the circle.
//!
//! None of the windows covers the monitor the cursor is on. Windows treats one that does as a fullscreen
//! app, and moving it makes the taskbar flip above and below it dozens of times a second (visible as
//! taskbar flicker).

use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};
use std::slice;

use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, SIZE, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    AC_SRC_ALPHA, BITMAPINFO, BITMAPINFOHEADER, BLACK_BRUSH, BLENDFUNCTION, CreateCompatibleDC, CreateDIBSection, DIB_RGB_COLORS,
    DeleteDC, DeleteObject, GetDC, GetStockObject, HBITMAP, HDC, HGDIOBJ, ReleaseDC, SelectObject,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    BeginDeferWindowPos, CreateWindowExW, DefWindowProcW, DeferWindowPos, DestroyWindow, EndDeferWindowPos, HWND_TOPMOST,
    LWA_ALPHA, RegisterClassW, RemovePropW, SW_HIDE, SW_SHOWNOACTIVATE, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SWP_NOZORDER,
    SetLayeredWindowAttributes, SetPropW, SetWindowPos, ShowWindow, ULW_ALPHA, UPDATELAYEREDWINDOWINFO,
    UpdateLayeredWindowIndirect, WM_DPICHANGED, WNDCLASSW, WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST,
    WS_EX_TRANSPARENT, WS_POPUP,
};
use windows_sys::core::w;

use lupa::motion::Motion;
use lupa::settings::Settings;
use lupa::shade::{self, Circle, Rect};

/// Window property the shell checks before treating a window as fullscreen.
const NON_RUDE: *const u16 = w!("NonRudeHWND");

/// The picture of the circle, a square. Kept only while the spotlight is on.
struct Image {
    dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *mut u32,
    side: usize,
}

impl Image {
    fn new(side: i32) -> Option<Self> {
        let mut info: BITMAPINFO = unsafe { zeroed() };
        info.bmiHeader = BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: side,
            biHeight: -side, // top-down rows
            biPlanes: 1,
            biBitCount: 32,
            ..unsafe { zeroed() }
        };
        unsafe {
            let screen = GetDC(null_mut());
            let dc = CreateCompatibleDC(screen);
            let mut bits: *mut c_void = null_mut();
            let bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &mut bits, null_mut(), 0);
            ReleaseDC(null_mut(), screen);
            if bitmap.is_null() || bits.is_null() {
                DeleteDC(dc);
                return None;
            }
            let old = SelectObject(dc, bitmap);
            Some(Self { dc, bitmap, old, bits: bits.cast(), side: side as usize })
        }
    }

    fn pixels(&mut self) -> &mut [u32] {
        // The bitmap is 32 bits per pixel, so it has exactly this many, and lives as long as self.
        unsafe { slice::from_raw_parts_mut(self.bits, self.side * self.side) }
    }
}

impl Drop for Image {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.old);
            DeleteObject(self.bitmap);
            DeleteDC(self.dc);
        }
    }
}

pub struct Spotlight {
    circle: HWND,
    /// Left, right, above and below the circle.
    around: [HWND; 4],
    visible: bool,

    // The look, in on-screen pixels; the edge is the soft border between the circle and the dimming.
    radius: f64,
    edge: f64,
    dim: u8,
    /// Half the size of the circle's window: enough for the circle at 1x, when it's biggest.
    half: i32,

    // What the windows currently show.
    drawn_level: f64,
    drawn_opacity: f64,
    image: Option<Image>,
}

unsafe extern "system" fn window_proc(window: HWND, message: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match message {
        // The size doesn't depend on the scaling of the monitor it's on.
        WM_DPICHANGED => 0,
        _ => unsafe { DefWindowProcW(window, message, wparam, lparam) },
    }
}

fn create_window() -> HWND {
    unsafe {
        let instance = GetModuleHandleW(null());
        let class = WNDCLASSW {
            lpfnWndProc: Some(window_proc),
            hInstance: instance,
            hbrBackground: GetStockObject(BLACK_BRUSH),
            lpszClassName: w!("LupaSpotlight"),
            ..zeroed()
        };
        RegisterClassW(&class); // Fails harmlessly after the first window.
        let style = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        let window =
            CreateWindowExW(style, class.lpszClassName, w!(""), WS_POPUP, 0, 0, 0, 0, null_mut(), null_mut(), instance, null());
        // Also tell the shell not to treat this window as fullscreen. Must be set before it's first shown.
        SetPropW(window, NON_RUDE, 1 as _);
        window
    }
}

impl Spotlight {
    pub fn new(settings: &Settings) -> Self {
        let mut spotlight = Self {
            circle: create_window(),
            around: std::array::from_fn(|_| create_window()),
            visible: false,
            radius: 0.0,
            edge: 0.0,
            dim: 0,
            half: 0,
            drawn_level: 0.0,
            drawn_opacity: 0.0,
            image: None,
        };
        spotlight.set_look(settings);
        spotlight
    }

    pub fn set_look(&mut self, settings: &Settings) {
        self.radius = settings.spotlight_radius;
        self.edge = settings.spotlight_edge;
        self.dim = (255.0 * settings.spotlight_darkness / 100.0).round() as u8;
        self.half = (self.radius + self.edge).ceil() as i32 + 1;
        // Forces a full redraw.
        self.image = None;
    }

    fn windows(&self) -> [HWND; 5] {
        let [left, right, above, below] = self.around;
        [self.circle, left, right, above, below]
    }

    /// Centers the clear circle on this desktop point; following the cursor is just moving windows.
    pub fn show(&mut self, cursor: (i32, i32), motion: &Motion, screen: Rect) {
        let (level, opacity) = (motion.level, motion.opacity);
        let new_image = self.image.is_none();
        if new_image {
            self.image = Image::new(2 * self.half);
        }
        if new_image || level != self.drawn_level {
            self.draw_circle(level, opacity, new_image);
        } else if opacity != self.drawn_opacity {
            self.fade_circle(opacity);
        }
        if new_image || opacity != self.drawn_opacity {
            let alpha = (f64::from(self.dim) * opacity).round() as u8;
            for window in self.around {
                unsafe { SetLayeredWindowAttributes(window, 0, alpha, LWA_ALPHA) };
            }
        }
        self.drawn_level = level;
        self.drawn_opacity = opacity;
        self.place(shade::pieces(cursor, screen, level, self.half));

        if !self.visible {
            for window in self.windows() {
                unsafe {
                    SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                    ShowWindow(window, SW_SHOWNOACTIVATE);
                }
            }
            self.visible = true;
        }
    }

    pub fn hide(&mut self) {
        if !self.visible {
            return;
        }
        for window in self.windows() {
            unsafe { ShowWindow(window, SW_HIDE) };
        }
        self.visible = false;
        self.image = None;
    }

    /// Moves all windows in one batch so the seams between them never show.
    fn place(&self, pieces: [Rect; 5]) {
        unsafe {
            let mut batch = BeginDeferWindowPos(5);
            for (window, at) in self.windows().into_iter().zip(pieces) {
                if !batch.is_null() {
                    let (width, height) = (at.right - at.left, at.bottom - at.top);
                    let flags = SWP_NOZORDER | SWP_NOACTIVATE;
                    batch = DeferWindowPos(batch, window, null_mut(), at.left, at.top, width, height, flags);
                }
            }
            if !batch.is_null() {
                EndDeferWindowPos(batch);
            }
        }
    }

    fn draw_circle(&mut self, level: f64, opacity: f64, new_image: bool) {
        let side = 2 * self.half;
        let (radius, edge) = (self.radius / level, self.edge / level);
        let mut changed = Rect { left: 0, top: 0, right: side, bottom: side };
        if !new_image {
            // Only the circle changes, plus whatever it covered in the previous frame.
            let outer = ((self.radius + self.edge) / level.min(self.drawn_level)).ceil() as i32 + 1;
            let (from, to) = ((self.half - outer).max(0), (self.half + outer).min(side));
            changed = Rect { left: from, top: from, right: to, bottom: to };
        }

        let circle = Circle { center: (self.half, self.half), radius, edge, dim: self.dim };
        let Some(image) = &mut self.image else { return };
        let stride = image.side;
        shade::fill(image.pixels(), stride, circle, changed);

        let size = SIZE { cx: side, cy: side };
        let source = POINT { x: 0, y: 0 };
        let dirty = RECT { left: changed.left, top: changed.top, right: changed.right, bottom: changed.bottom };
        let blend = blend(opacity);
        let info = UPDATELAYEREDWINDOWINFO {
            cbSize: size_of::<UPDATELAYEREDWINDOWINFO>() as u32,
            psize: &size,
            hdcSrc: image.dc,
            pptSrc: &source,
            pblend: &blend,
            dwFlags: ULW_ALPHA,
            prcDirty: &dirty,
            ..unsafe { zeroed() }
        };
        unsafe { UpdateLayeredWindowIndirect(self.circle, &info) };
    }

    /// Changes how see-through the circle's window is, keeping its picture.
    fn fade_circle(&self, opacity: f64) {
        let blend = blend(opacity);
        let info = UPDATELAYEREDWINDOWINFO {
            cbSize: size_of::<UPDATELAYEREDWINDOWINFO>() as u32,
            pblend: &blend,
            dwFlags: ULW_ALPHA,
            ..unsafe { zeroed() }
        };
        unsafe { UpdateLayeredWindowIndirect(self.circle, &info) };
    }
}

fn blend(opacity: f64) -> BLENDFUNCTION {
    BLENDFUNCTION { SourceConstantAlpha: (255.0 * opacity).round() as u8, AlphaFormat: AC_SRC_ALPHA as u8, ..unsafe { zeroed() } }
}

impl Drop for Spotlight {
    fn drop(&mut self) {
        self.image = None;
        for window in self.windows() {
            unsafe {
                RemovePropW(window, NON_RUDE);
                DestroyWindow(window);
            }
        }
    }
}
