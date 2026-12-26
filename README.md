<p align="center">
  <img src="docs/icon.svg" width="112" alt="">
</p>

<h1 align="center">Lupa</h1>

<p align="center">
  Press a hotkey, zoom in around your cursor.<br>
  A tiny screen magnifier for Windows that stays out of the way.
</p>

<p align="center">
  <a href="https://github.com/kayfgit/Lupa/raw/main/dist/LupaSetup-2.0.0.0.exe"><b>Download</b></a> ·
  <a href="#using-lupa">Using Lupa</a> ·
  <a href="#settings">Settings</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png">
    <img src="docs/settings-light.png" width="720" alt="Lupa's settings: hotkeys on the left, zoom and spotlight options on the right">
  </picture>
</p>

## TL;DR

- **What it does:** press a hotkey and the screen zooms in around your cursor. Scroll to zoom further, press it again to go back.
- **Why use it:** there's no toolbar or window in the way. The view follows your mouse, and everything except the spot you're pointing at is dimmed.
- **Make it yours:** pick any hotkey or an extra mouse button, and adjust everything else in one window.
- **What it costs you:** nothing. It's free and open source, one small program with nothing else to install.

## Install

1. Download and run [LupaSetup-2.0.0.0.exe](https://github.com/kayfgit/Lupa/raw/main/dist/LupaSetup-2.0.0.0.exe). It installs for your account only, so it doesn't ask for administrator rights.
2. Windows may show "Windows protected your PC", because the installer isn't signed. Click **More info**, then **Run anyway**.

To update, run the newer installer; your settings stay. To uninstall, use **Settings › Apps**.

Lupa needs Windows 10 (version 1703 or later) or Windows 11.

## Using Lupa

| To | Do this |
|---|---|
| Zoom in or back out | Press **Alt+Q** |
| Change how far you're zoomed in | Scroll |
| Look around | Move the mouse; the view follows |
| Change the hotkey and other common options | Right-click Lupa's icon next to the clock |
| Open all settings | Double-click the icon, or open Lupa again |
| Close Lupa | Right-click the icon, then **Exit Lupa** |

If another app already uses Alt+Q, Lupa tells you and lets you choose a different hotkey.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/panel-dark.png">
    <img src="docs/panel-light.png" width="400" alt="The panel that opens from the tray icon: zoom hotkey, starting zoom and a few switches">
  </picture>
</p>

## Settings

Changes apply right away, even while you're zoomed in.

**Hotkeys.** Click one, then press the new combination. Extra mouse buttons work too. All but the first are optional.

| Hotkey | What it does |
|---|---|
| Zoom | Switches zoom on and off, or zooms only while you **hold** it |
| Zoom in, Zoom out | Change the zoom without a mouse wheel. They only work while zoomed in, so keys like Page Up are fine |
| Spotlight on or off | Dims the screen around the cursor, with or without zoom. Handy for presenting |

**Zoom**

| Setting | Default |  |
|---|---|---|
| Starting zoom | 2x | How far the hotkey zooms in |
| Remember the last zoom | Off | Start where you left off instead, even after a restart |
| Smallest and largest zoom | 1x, 20x | How far scrolling can go |
| Scroll to change the zoom | On | Turn it off to scroll pages as usual while zoomed in |
| Zoom per scroll step | 25% | Lower is finer |
| Smooth zoom | Same as Windows | Glide between zoom levels; starts off if you've turned off animations in Windows |
| Show the mouse cursor | On | Turn it off to hide the cursor while zoomed in |

**Spotlight**

| Setting | Default |  |
|---|---|---|
| Dim around the cursor | On | Whether zooming in also turns on the spotlight |
| Circle radius | 200 px | |
| Soft edge | 40 px | 0 makes the circle sharp |
| Darkness | 67% | 100% is solid black |

The settings are stored in `%APPDATA%\Lupa\Lupa.ini`. To carry Lupa on a USB stick, put an empty `Lupa.ini` next to `Lupa.exe` and it keeps them there instead.

## Known limitations

- Several monitors are only tested with virtual ones, in different sizes and positions. If you have the real thing, [tell us how it goes](https://github.com/kayfgit/Lupa/issues/2).

## Building from source

Lupa is written in [Rust](https://rustup.rs) and needs the Microsoft C++ build tools, which Rust's installer offers to set up. `cargo run` builds and starts it. `package.cmd` builds the installer into `dist\`, and needs [Inno Setup 6](https://jrsoftware.org/isdl.php).

CI runs these on every pull request. It also installs, runs and uninstalls Lupa, tries it on virtual monitors in several layouts, and clicks through its windows:

```powershell
cargo fmt --check                          # formatter
cargo clippy --all-targets -- -D warnings  # linter
cargo test                                 # tests
```

| File | What's in it |
|---|---|
| `src\win\app.rs` | The app itself: hotkeys, mouse, zooming |
| `src\win\spotlight.rs`, `src\shade.rs` | The dimmed area around the cursor, and how it's drawn |
| `src\motion.rs` | Smooth movement between zoom levels |
| `src\hotkey.rs`, `src\settings.rs` | Hotkeys and settings, and how they're stored |
| `src\ui.rs`, `ui\` | The settings window and the tray panel, made with [Slint](https://slint.dev) |

`docs\make-icon.py` draws the icon, and `cargo test -- --ignored pictures` the pictures above.

## License

Copyright (C) 2026 Kayf

Lupa is free software: you can redistribute it and/or modify it under the
terms of the GNU General Public License as published by the Free Software
Foundation, either version 3 of the License, or (at your option) any later
version. See [LICENSE](LICENSE).

Slint, which draws the windows, is used under version 3 only, so that's the version that applies to
the finished program.
