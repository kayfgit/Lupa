//! Dims everything except a circle around the cursor, using click-through, always-on-top windows.
//! Fullscreen magnification scales these windows along with everything else, so they are sized and
//! positioned in unmagnified desktop coordinates, shrunk by the zoom level to look right on screen.
//!
//! The dimming is split into a left and a right window that meet at the cursor. Windows treats a
//! single window covering a whole monitor as a fullscreen app, and moving one makes the taskbar flip
//! above and below it dozens of times a second (visible as taskbar flicker). Neither half can cover
//! the monitor.

use std::ffi::c_void;
use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};
use std::slice;

use windows_sys::Win32::Foundation::{HWND, POINT, RECT, SIZE};
use windows_sys::Win32::Graphics::Gdi::{
    AC_SRC_ALPHA, BITMAPINFO, BITMAPINFOHEADER, BLENDFUNCTION, CreateCompatibleDC, CreateDIBSection, DIB_RGB_COLORS, DeleteDC,
    DeleteObject, GetDC, HBITMAP, HDC, HGDIOBJ, ReleaseDC, SelectObject,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    BeginDeferWindowPos, CreateWindowExW, DefWindowProcW, DeferWindowPos, DestroyWindow, EndDeferWindowPos, HWND_TOPMOST,
    RegisterClassW, RemovePropW, SW_HIDE, SW_SHOWNOACTIVATE, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SWP_NOZORDER, SetPropW,
    SetWindowPos, ShowWindow, ULW_ALPHA, UPDATELAYEREDWINDOWINFO, UpdateLayeredWindowIndirect, WNDCLASSW, WS_EX_LAYERED,
    WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_POPUP,
};
use windows_sys::core::w;

use lupa::motion::Motion;
use lupa::settings::Settings;
use lupa::shade::{self, Circle, Reach, Rect};

/// Window property the shell checks before treating a window as fullscreen.
const NON_RUDE: *const u16 = w!("NonRudeHWND");

/// The picture, kept only while it's changing: at 1x it's four times the size of the screen.
struct Image {
    dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *mut u32,
    width: usize,
    height: usize,
}

impl Image {
    fn new(reach: Reach) -> Option<Self> {
        let (width, height) = (reach.left + reach.right, reach.top + reach.bottom);
        let mut info: BITMAPINFO = unsafe { zeroed() };
        info.bmiHeader = BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: width,
            biHeight: -height, // top-down rows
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
            Some(Self { dc, bitmap, old, bits: bits.cast(), width: width as usize, height: height as usize })
        }
    }

    fn pixels(&mut self) -> &mut [u32] {
        // The bitmap is 32 bits per pixel, so it has exactly this many, and lives as long as self.
        unsafe { slice::from_raw_parts_mut(self.bits, self.width * self.height) }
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
    left: HWND,
    right: HWND,
    visible: bool,

    // The look, in on-screen pixels; the edge is the soft border between the circle and the dimming.
    radius: f64,
    edge: f64,
    dim: u8,

    // What the windows currently show.
    drawn_level: f64,
    drawn_opacity: f64,
    drawn_outer: f64,
    /// The halves meet at the circle's center.
    reach: Reach,
    image: Option<Image>,
}

fn create_half() -> HWND {
    unsafe {
        let instance = GetModuleHandleW(null());
        let class =
            WNDCLASSW { lpfnWndProc: Some(DefWindowProcW), hInstance: instance, lpszClassName: w!("LupaSpotlight"), ..zeroed() };
        RegisterClassW(&class); // Fails harmlessly for the second half.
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
            left: create_half(),
            right: create_half(),
            visible: false,
            radius: 0.0,
            edge: 0.0,
            dim: 0,
            drawn_level: 0.0,
            drawn_opacity: 0.0,
            drawn_outer: 0.0,
            reach: Reach::default(),
            image: None,
        };
        spotlight.set_look(settings);
        spotlight
    }

    pub fn set_look(&mut self, settings: &Settings) {
        self.radius = settings.spotlight_radius;
        self.edge = settings.spotlight_edge;
        self.dim = (255.0 * settings.spotlight_darkness / 100.0).round() as u8;
        // Forces a full redraw.
        self.image = None;
        self.drawn_level = 0.0;
    }

    /// Centers the clear circle on desktop point (x, y); following the cursor is just a window move.
    pub fn show(&mut self, (x, y): (i32, i32), motion: &Motion, screen: Rect) {
        // The halves meet at x. At 1x, a right half starting exactly at the screen's left edge would
        // cover the whole monitor, so keep the seam a pixel inside; a 1px shift isn't visible.
        let x = x.max(screen.left + 1);
        let (level, opacity, moving) = (motion.level, motion.opacity, motion.moving());

        let needed = if moving {
            Reach::from_cursor((x, y), screen, level.min(motion.target_level))
        } else {
            Reach::from_anywhere(screen, level)
        };
        let covered = self.reach.covers(&needed);
        if level != self.drawn_level || opacity != self.drawn_opacity || !covered {
            let new_image = self.image.is_none() || !covered;
            if new_image {
                // Some room for the cursor to move before the animation is over.
                let (spare_x, spare_y) =
                    if moving { ((screen.right - screen.left) / 8, (screen.bottom - screen.top) / 8) } else { (0, 0) };
                self.reach = Reach {
                    left: needed.left + spare_x,
                    top: needed.top + spare_y,
                    right: needed.right + spare_x,
                    bottom: needed.bottom + spare_y,
                };
                self.image = None; // Free the old one before making another this big.
                self.image = Image::new(self.reach);
            }
            self.redraw(x, y - self.reach.top, level, opacity, new_image);
            self.drawn_level = level;
            self.drawn_opacity = opacity;
        } else {
            self.move_to(x, y - self.reach.top);
        }
        if !moving {
            self.image = None;
        }

        if !self.visible {
            for half in [self.left, self.right] {
                unsafe {
                    SetWindowPos(half, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                    ShowWindow(half, SW_SHOWNOACTIVATE);
                }
            }
            self.visible = true;
        }
    }

    pub fn hide(&mut self) {
        if !self.visible {
            return;
        }
        unsafe {
            ShowWindow(self.left, SW_HIDE);
            ShowWindow(self.right, SW_HIDE);
        }
        self.visible = false;
        self.image = None;
    }

    /// Moves both halves in one batch so the seam between them never shows.
    fn move_to(&self, seam: i32, top: i32) {
        let flags = SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE;
        unsafe {
            let mut batch = BeginDeferWindowPos(2);
            for (half, x) in [(self.left, seam - self.reach.left), (self.right, seam)] {
                if !batch.is_null() {
                    batch = DeferWindowPos(batch, half, null_mut(), x, top, 0, 0, flags);
                }
            }
            if !batch.is_null() {
                EndDeferWindowPos(batch);
            }
        }
    }

    fn redraw(&mut self, seam: i32, top: i32, level: f64, opacity: f64, new_image: bool) {
        let reach = self.reach;
        let (width, height) = (reach.left + reach.right, reach.top + reach.bottom);
        let (radius, edge) = (self.radius / level, self.edge / level);
        let mut changed = Rect { left: 0, top: 0, right: width, bottom: height };
        if !new_image {
            // Only the circle changes, plus whatever it covered in the previous frame.
            let outer = (radius + edge).max(self.drawn_outer).ceil() as i32 + 1;
            changed = Rect {
                left: (reach.left - outer).max(0),
                top: (reach.top - outer).max(0),
                right: (reach.left + outer).min(width),
                bottom: (reach.top + outer).min(height),
            };
        }
        self.drawn_outer = radius + edge;

        let circle = Circle { center: (reach.left, reach.top), radius, edge, dim: self.dim };
        let Some(image) = &mut self.image else { return };
        let stride = image.width;
        shade::fill(image.pixels(), stride, circle, changed);
        let dc = image.dc;
        upload(self.left, dc, (0, reach.left, height), changed, (seam - reach.left, top), opacity);
        upload(self.right, dc, (reach.left, width, height), changed, (seam, top), opacity);
    }
}

/// Shows the columns `from..to` of the picture in a half window, refreshing only what changed.
fn upload(half: HWND, dc: HDC, (from, to, height): (i32, i32, i32), changed: Rect, (x, y): (i32, i32), opacity: f64) {
    let position = POINT { x, y };
    let size = SIZE { cx: to - from, cy: height };
    let source = POINT { x: from, y: 0 };
    let blend = BLENDFUNCTION {
        SourceConstantAlpha: (255.0 * opacity).round() as u8,
        AlphaFormat: AC_SRC_ALPHA as u8,
        ..unsafe { zeroed() }
    };
    let left = changed.left.max(from);
    let dirty =
        RECT { left: left - from, top: changed.top, right: changed.right.min(to).max(left) - from, bottom: changed.bottom };
    let info = UPDATELAYEREDWINDOWINFO {
        cbSize: size_of::<UPDATELAYEREDWINDOWINFO>() as u32,
        hdcDst: null_mut(),
        pptDst: &position,
        psize: &size,
        hdcSrc: dc,
        pptSrc: &source,
        crKey: 0,
        pblend: &blend,
        dwFlags: ULW_ALPHA,
        prcDirty: &dirty,
    };
    unsafe { UpdateLayeredWindowIndirect(half, &info) };
}

impl Drop for Spotlight {
    fn drop(&mut self) {
        self.image = None;
        for half in [self.left, self.right] {
            unsafe {
                RemovePropW(half, NON_RUDE);
                DestroyWindow(half);
            }
        }
    }
}
