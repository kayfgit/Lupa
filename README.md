# Lupa

A small Windows screen magnifier that zooms in around your cursor with a hotkey.

## Features

- **Zoom with a hotkey:** press **Alt+Q** to zoom in 2x around your cursor. Press **Alt+Q** again to zoom back out.
- **Follows your cursor:** while zoomed, the view pans as you move the mouse, so the cursor never leaves the screen.
- **Scroll to change the zoom:** scroll up to zoom in and down to zoom out, anywhere from 1x to 20x. Scrolling out to 1x keeps you in zoom mode; only Alt+Q turns it off. While zoomed, scrolling controls the zoom instead of the app under the cursor.
- **Spotlight:** a clear circle stays around your cursor and the rest of the screen is dimmed, so it's easy to see where you're pointing.
- **Runs in the tray:** Lupa sits in the system tray. Right-click its icon for:
  - **Start with Windows**, to start Lupa when you sign in.
  - **Exit**, to close Lupa.
- **Lightweight:** a single small program with no extra dependencies.

## Requirements

Windows 10 (version 1703 or later) or Windows 11.

## Install

1. Download and run `LupaSetup-<version>.exe`.
2. Choose whether Lupa should start when you sign in (on by default) and whether to add a desktop shortcut.

Lupa installs for your user account only, so no administrator rights are needed. Uninstall it from **Settings → Apps**.

The installer isn't digitally signed yet, so Windows may show "Windows protected your PC". Click **More info → Run anyway** to continue.

## Known limitations

- Only tested with a single monitor.
- If another app already uses Alt+Q, Lupa can't register the hotkey and will tell you when it starts.

## Building from source

- `build.cmd` builds `Lupa.exe` using the C# compiler included with Windows (.NET Framework 4).
- `package.cmd` builds `Lupa.exe` and then the installer into `dist\`. It needs [Inno Setup 6](https://jrsoftware.org/isdl.php).

The hotkey, zoom limits and scroll step are set near the top of `Zoom.cs`. The spotlight's size, soft edge and dimming are set at the top of `Spotlight.cs`.

## License

Copyright (C) 2026 Kayf

Lupa is free software: you can redistribute it and/or modify it under the
terms of the GNU General Public License as published by the Free Software
Foundation, either version 3 of the License, or (at your option) any later
version. See [LICENSE](LICENSE).
