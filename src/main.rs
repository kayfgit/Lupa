#![windows_subsystem = "windows"]

#[cfg(not(windows))]
compile_error!("Lupa only runs on Windows for now.");

mod ui;
mod win;

use std::ptr::null;

use windows_sys::Win32::Foundation::{ERROR_ALREADY_EXISTS, GetLastError};
use windows_sys::Win32::System::Threading::CreateMutexW;
use windows_sys::Win32::UI::HiDpi::{DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext};
use windows_sys::Win32::UI::WindowsAndMessaging::{ASFW_ANY, AllowSetForegroundWindow, FindWindowW, PostMessageW};
use windows_sys::core::w;

use win::{app, startup};

fn main() {
    // So that cursor coordinates are real pixels.
    unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
    let quiet = std::env::args().any(|arg| arg == startup::STARTUP_ARG);

    // The installer (installer\Lupa.iss) uses this name to tell whether Lupa is running. Windows frees it
    // when Lupa exits.
    let already_running = unsafe {
        CreateMutexW(null(), 1, w!("Lupa-SingleInstance"));
        GetLastError() == ERROR_ALREADY_EXISTS
    };
    if !already_running {
        app::run(quiet);
    } else if !quiet {
        // Opening Lupa again is a way to get to its settings.
        unsafe {
            AllowSetForegroundWindow(ASFW_ANY);
            PostMessageW(FindWindowW(null(), app::WINDOW_TITLE), app::WM_APP_SHOW_SETTINGS, 0, 0);
        }
    }
}
