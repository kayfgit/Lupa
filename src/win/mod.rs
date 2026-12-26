//! Everything that talks to Windows.

pub mod app;
pub mod spotlight;
pub mod startup;
pub mod tray;

/// Text as Windows wants it: UTF-16 with a zero at the end.
pub fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}
