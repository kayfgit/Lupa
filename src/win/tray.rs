//! Lupa's icon next to the clock, with its messages and menu.

use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};

use windows_sys::Win32::Foundation::{HWND, POINT};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Shell::{
    NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_NONE, NIIF_WARNING, NIM_ADD, NIM_DELETE, NIM_MODIFY, NOTIFYICONDATAW,
    Shell_NotifyIconW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreatePopupMenu, DestroyIcon, DestroyMenu, GetCursorPos, GetSystemMetrics, HICON, IMAGE_ICON, LoadImageW,
    MF_CHECKED, MF_SEPARATOR, MF_STRING, SM_CXSMICON, SM_CYSMICON, SetForegroundWindow, SetMenuDefaultItem, TPM_RETURNCMD,
    TPM_RIGHTBUTTON, TrackPopupMenu,
};

use super::wide;

/// Sent to the owner window; lParam says what happened.
pub const WM_TRAY: u32 = 0x8004;
/// The icon in the exe (see build.rs).
const ICON_RESOURCE: usize = 1;

pub struct Tray {
    owner: HWND,
    icon: HICON,
    tip: String,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Choice {
    Settings = 1,
    StartWithWindows,
    Exit,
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

/// Shows the menu at the cursor and waits for a choice. Other messages keep being handled meanwhile.
pub fn show_menu(owner: HWND, starts_with_windows: bool) -> Option<Choice> {
    let add = |menu, choice: Choice, text: &str, checked: bool| unsafe {
        let flags = MF_STRING | if checked { MF_CHECKED } else { 0 };
        AppendMenuW(menu, flags, choice as usize, wide(text).as_ptr());
    };
    let chosen = unsafe {
        let menu = CreatePopupMenu();
        add(menu, Choice::Settings, "Settings...", false);
        add(menu, Choice::StartWithWindows, "Start with Windows", starts_with_windows);
        AppendMenuW(menu, MF_SEPARATOR, 0, null());
        add(menu, Choice::Exit, "Exit", false);
        SetMenuDefaultItem(menu, Choice::Settings as u32, 0);

        let mut at = POINT { x: 0, y: 0 };
        GetCursorPos(&mut at);
        // Without this the menu wouldn't close when clicking somewhere else.
        SetForegroundWindow(owner);
        let chosen = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, at.x, at.y, 0, owner, null_mut());
        DestroyMenu(menu);
        chosen
    };
    [Choice::Settings, Choice::StartWithWindows, Choice::Exit].into_iter().find(|choice| *choice as i32 == chosen)
}
