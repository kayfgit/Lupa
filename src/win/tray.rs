//! Lupa's icon next to the clock, with its messages.

use std::mem::{size_of, zeroed};
use std::ptr::null;

use windows_sys::Win32::Foundation::{HWND, POINT, RECT};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Shell::{
    NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_NONE, NIIF_WARNING, NIM_ADD, NIM_DELETE, NIM_MODIFY, NOTIFYICONDATAW,
    NOTIFYICONIDENTIFIER, Shell_NotifyIconGetRect, Shell_NotifyIconW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    DestroyIcon, GetCursorPos, GetSystemMetrics, HICON, IMAGE_ICON, LoadImageW, SM_CXSMICON, SM_CYSMICON,
};

/// Sent to the owner window; lParam says what happened.
pub const WM_TRAY: u32 = 0x8004;
/// The icon in the exe (see build.rs).
const ICON_RESOURCE: usize = 1;

pub struct Tray {
    owner: HWND,
    icon: HICON,
    tip: String,
}

fn copy(text: &str, field: &mut [u16]) {
    // Stops one short, so there's always a zero at the end.
    for (to, from) in field.iter_mut().rev().skip(1).rev().zip(text.encode_utf16()) {
        *to = from;
    }
}

impl Tray {
    pub fn new(owner: HWND, tip: String) -> Self {
        let icon = unsafe {
            let (width, height) = (GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON));
            LoadImageW(GetModuleHandleW(null()), ICON_RESOURCE as *const u16, IMAGE_ICON, width, height, 0)
        };
        let tray = Self { owner, icon, tip };
        tray.add();
        tray
    }

    fn data(&self) -> NOTIFYICONDATAW {
        NOTIFYICONDATAW { cbSize: size_of::<NOTIFYICONDATAW>() as u32, hWnd: self.owner, uID: 1, ..unsafe { zeroed() } }
    }

    /// Also needed again whenever the taskbar restarts.
    pub fn add(&self) {
        let mut data = self.data();
        data.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
        data.hIcon = self.icon;
        data.uCallbackMessage = WM_TRAY;
        copy(&self.tip, &mut data.szTip);
        unsafe { Shell_NotifyIconW(NIM_ADD, &data) };
    }

    /// The middle of the icon on screen, for opening something next to it.
    pub fn position(&self) -> (i32, i32) {
        let id = NOTIFYICONIDENTIFIER {
            cbSize: size_of::<NOTIFYICONIDENTIFIER>() as u32,
            hWnd: self.owner,
            uID: 1,
            ..unsafe { zeroed() }
        };
        let mut rect = RECT { left: 0, top: 0, right: 0, bottom: 0 };
        if unsafe { Shell_NotifyIconGetRect(&id, &mut rect) } == 0 {
            return (i32::midpoint(rect.left, rect.right), i32::midpoint(rect.top, rect.bottom));
        }
        let mut cursor = POINT { x: 0, y: 0 };
        unsafe { GetCursorPos(&mut cursor) };
        (cursor.x, cursor.y)
    }

    pub fn set_tip(&mut self, tip: String) {
        if tip == self.tip {
            return;
        }
        self.tip = tip;
        let mut data = self.data();
        data.uFlags = NIF_TIP;
        copy(&self.tip, &mut data.szTip);
        unsafe { Shell_NotifyIconW(NIM_MODIFY, &data) };
    }

    pub fn notify(&self, title: &str, text: &str, warning: bool) {
        let mut data = self.data();
        data.uFlags = NIF_INFO;
        data.dwInfoFlags = if warning { NIIF_WARNING } else { NIIF_NONE };
        copy(title, &mut data.szInfoTitle);
        copy(text, &mut data.szInfo);
        unsafe { Shell_NotifyIconW(NIM_MODIFY, &data) };
    }
}

impl Drop for Tray {
    fn drop(&mut self) {
        unsafe {
            Shell_NotifyIconW(NIM_DELETE, &self.data());
            DestroyIcon(self.icon);
        }
    }
}
