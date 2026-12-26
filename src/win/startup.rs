//! "Start with Windows": the same registry value the installer writes.

use std::ptr::null_mut;

use windows_sys::Win32::System::Registry::{
    HKEY_CURRENT_USER, REG_SZ, RRF_RT_REG_SZ, RegDeleteKeyValueW, RegGetValueW, RegSetKeyValueW,
};
use windows_sys::core::w;

use super::wide;

/// Passed by the sign-in startup entry, so Lupa starts quietly.
pub const STARTUP_ARG: &str = "--startup";
const KEY: *const u16 = w!("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
const NAME: *const u16 = w!("Lupa");

pub fn is_on() -> bool {
    unsafe { RegGetValueW(HKEY_CURRENT_USER, KEY, NAME, RRF_RT_REG_SZ, null_mut(), null_mut(), null_mut()) == 0 }
}

pub fn set(on: bool) {
    if !on {
        unsafe { RegDeleteKeyValueW(HKEY_CURRENT_USER, KEY, NAME) };
        return;
    }
    let Ok(exe) = std::env::current_exe() else { return };
    let command = wide(&format!("\"{}\" {STARTUP_ARG}", exe.display()));
    let bytes = u32::try_from(command.len() * 2).unwrap_or(0);
    unsafe { RegSetKeyValueW(HKEY_CURRENT_USER, KEY, NAME, REG_SZ, command.as_ptr().cast(), bytes) };
}
