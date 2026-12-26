# Changelog

## Unreleased

### Features

* a setting to hide the mouse cursor while zoomed in; it stays visible unless you turn it off

## 1.1.0 (2026-12-25)

**TL;DR**

- You can now change the hotkey, and nearly everything else, in a new settings window.
- Zoom can remember where you left it, glide smoothly, or last only while you hold the hotkey.
- If another app already uses your hotkey, Lupa helps you pick a new one instead of closing.
- Zooming works with several monitors, wherever they are.

### Features

* a settings window, opened by double-clicking the tray icon or opening Lupa again; changes apply right away and are kept in `%APPDATA%\Lupa\Lupa.ini`, or in a `Lupa.ini` next to `Lupa.exe` if there is one
* the zoom hotkey can be any key combination, function key or extra mouse button (it was always Alt+Q)
* optional hotkeys for zooming in, zooming out, and switching the spotlight on or off, which also works without zoom
* hold mode: zoom only while the hotkey is held
* zoom can start where you last left it, even after a restart
* smooth zoom, which starts out following Windows' own animation setting
* the starting, smallest and largest zoom, the scroll step, and the spotlight's size, edge and darkness can be changed, and the spotlight or scrolling to zoom can be turned off
* a new icon

### Bug Fixes

* Lupa no longer closes when another app has its hotkey: it opens the settings to choose another, and takes the hotkey back if it becomes free
* the first zoom after starting Lupa is no longer about half a second late
* with a monitor to the left of or above the main one, zoom shows the right place and the spotlight covers every monitor
* the view no longer stops one step short of where the mouse did

### Changes

* uninstalling also removes Lupa's settings

## 1.0.0 (2026-09-15)

* first version: zoom around the cursor with Alt+Q, scroll to change the zoom, and a spotlight that dims the rest of the screen
