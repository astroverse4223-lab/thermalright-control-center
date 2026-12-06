# User guide

## First start

1. Close Thermalright's TRCC if it is running (check the notification area).
2. Start **Thermalright Control Center**. The app scans USB passively and connects to the devices it recognizes. An LED controller shows a model name like "Magic Qube, 65 LEDs" within a second or two.
3. Home shows your devices, CPU/GPU readings, a live preview of the lighting and LCD, and the active profile.

The title bar shows the active profile and how many devices are connected. A yellow **SIMULATION ACTIVE** badge appears whenever the simulator is on.

## Home

The overview page. Notices at the top explain anything that needs attention: a previous session that did not close normally, sensors that need full access, conflicting software, the simulator. Each notice has a button that takes you to the right page. The *Lighting output* switch turns all LEDs off or on.

## Device Manager

Lists every Thermalright device found, including ones the app cannot drive yet, with:

- **Verification badge**: *Hardware-verified* or *Unverified model* (see [COMPATIBILITY.md](COMPATIBILITY.md)).
- **Details**: USB ID, driver, USB location, the model's LED and zone counts, how it was identified (live handshake or cached result), and command-queue counters.
- **Reconnect**: closes and reopens the device.
- **Identify**: lights all LEDs white for two seconds.
- **Colour test**: shows red, green, blue and white in turn.
- **Model override**: for LED controllers, choose the layout by hand if a model is misidentified. Use only if the automatic result is wrong.
- **Hardware report**: saves a markdown and JSON report of USB devices and identification results.

## RGB Lighting

Pick a device at the top right. The preview on the left mirrors exactly what is sent to the device.

- **Lighting / Master brightness**: global on/off and brightness.
- **Zones**: off means *all zones synchronized*; on means each zone (for example digits, indicators and border on the Magic Qube) gets its own effect.
- **Effect modes**:
  - *Static*: one colour.
  - *Breathing*: slow pulse.
  - *Colour cycle*: whole device steps through the hue wheel.
  - *Rainbow*: hues travel across the LEDs.
  - *Temperature-linked*: cyan at 30 °C, then green at 50, yellow at 70, orange at 90 and red at 100 °C, using CPU or GPU temperature.
  - *Load-linked*: the same scale driven by CPU or GPU load in %.
  - *Off*: zone dark.

  If the linked sensor is unavailable (for example, CPU temperature without full sensor access), a warning appears and the zone shows its static colour rather than a guessed value.
- **Digital display** (models with digits): *Digits show* is either *Rotate through pages* or one page that stays on the digits, for example *CPU temperature*. A chosen page stays even when its sensor is unavailable; the digits then show `--`. *CPU temperature reading* chooses which of the CPU's temperatures the digits show:
  - *Motherboard CPU sensor* (default): a sensor on the motherboard at the CPU socket. Thermalright's TRCC shows this one whenever the board has it. It reads lowest and barely moves, but follows a real change slowly. On the development PC (i9-9900K, ASUS TUF Z390-PRO GAMING) it read about 37 °C at the desktop, against 42–49 °C for the package. Where the board has no such sensor, or it can't be identified with certainty, the digits show the package instead; the choice then says *not found*.
  - *Hottest point (CPU package)*: what most monitoring tools call CPU temperature. It reacts first and spikes the most.
  - *Average of the cores*: in between, usually a few degrees under the package (4–7 °C on the development PC).

  Programs differ in which one they show, so a number a few degrees off what another program shows is usually this. All three need full sensor access. *Smooth readings* (15 s by default) makes the digits follow the trend instead of every one-second reading. A CPU's package temperature can spike 20 °C for a second whenever a program starts and fall straight back, which looks like jumping. With smoothing, a lasting change shows about two thirds of its size after the set time, and the digits change by a degree or two at a time. A higher value is steadier but slower to follow a real change. *Off* shows each reading as measured. Temperature- and load-linked colors use the same smoothed values. While rotating, tick the readings to include (CPU/GPU temperature, load, clock, power…) and set how many seconds each page stays. *Skip unavailable* jumps over readings that have no sensor. *Next page* advances immediately (it is off while one page is chosen). The Home and Lighting pages name the reading currently on the digits. On the Magic Qube one indicator pair lights for each reading (CPU temperature, GPU temperature, GPU load, CPU load), and the preview shows which pair.
- **Scrolling text** (Magic Qube): type a message under *Scrolling text* and it runs across the two digits like a scrolling LED sign, as one page of the rotation. It scrolls once, then the readings continue. To show only the text, choose *Scrolling text* under *Digits show*: the message then runs again after each pass. *Scroll speed* sets the characters per second. The digits are seven-segment shapes, so most letters read well (A, b, C, d, E, F, H, L, P, S, U, Y…), while K, M, V, W and X are approximations. Characters with no shape, such as `!` or `%`, show as a gap. Accents are dropped (É → E). The border keeps its effect; the indicator dots stay dark, because the text is not a sensor reading.

## LCD Studio

### Theme designer
- **Panel** (top right) chooses which LCD receives the theme. *Preview only* designs without a panel. Picking a panel sets the canvas to its resolution, and *Canvas* lets you design for another one.
- **Add widget**: sensor value, text, clock, bar, gauge, history graph, image, shape.
- **Edit on canvas**: drag to move, drag the corner handle to resize. Arrow keys nudge 1 px (Shift = 10 px). Delete removes the widget. The grid button toggles snapping.
- **Layers** sets the order. The eye hides a layer; the arrows reorder; buttons duplicate and delete.
- **Properties** (right) edit the selected widget, or the theme and background when nothing is selected. A background can be a colour, a gradient, or media (image, GIF or video, with dimming).
- **Sensor widgets** can change colour above a *warning* and a *critical* threshold.
- **Undo/Redo**: Ctrl+Z / Ctrl+Y. **Save** (Ctrl+S) writes your theme. Built-in themes are never overwritten; saving one creates your copy. **Send to LCD** shows the theme on the selected panel.

### Media player
Choose an image, animated GIF/WebP or video and send it to the panel. Videos can be trimmed (start/end in seconds) and looped. Display options set rotation, fit (fill, fit, stretch, centre), zoom, offset, brightness and background colour.

## Theme Library

Cards with a live preview of every theme at the selected panel's resolution.

- **Use** sends a theme to the panel.
- **Edit** opens it in LCD Studio.
- **⋯** menu: duplicate, export as `.tcctheme`, delete (your themes only).
- **Import .tcctheme**: imports are checked before anything is written. Only a theme file plus the image and video files it references are accepted (no folders, no executables, at most 512 MB).

## Hardware Monitor

Cards for CPU, GPU, RAM, storage and fans, each with a 60-second sparkline and the sensor's source. Unavailable sensors are greyed out and marked *Unavailable on this system*. The notes above the cards say why, and what would make them available.

CPU temperature, CPU power and motherboard fans need two things: the PawnIO driver and administrator rights. The bar at the top offers both steps. *Install PawnIO driver* explains what will happen, downloads the official installer, checks it, and runs it after Windows asks for permission (details in [DRIVERS_AND_PERMISSIONS.md](DRIVERS_AND_PERMISSIONS.md)). *Restart with full sensor access* then restarts the app with administrator rights. Below the cards, the *All sensors* list shows every raw sensor reported by LibreHardwareMonitor and Windows, with a filter box.

## Fan Control

Read-only until every safety condition is met (see [COMPATIBILITY.md](COMPATIBILITY.md#fan-control)). When controllable headers exist:

1. Turn on **Allow the application to control fans** (a confirmation explains the risks).
2. On a header card, press **Run write test**. The app writes the current duty, reads it back and hands control back to the BIOS. Only headers that pass can be enabled.
3. Enable the header and choose a curve preset (Silent, Balanced, Performance, Full speed) or edit the points. You can also set the temperature source, the minimum duty and whether the header drives a pump (pumps never go below 60 %).

Safeguards:
- Above the **emergency temperature** (default 90 °C), every controlled fan runs at 100 %.
- Fan speed changes at most by the ramp rate per second, and a 3 °C hysteresis prevents oscillation.
- BIOS control comes back automatically when the app exits, crashes, the PC sleeps, or the curve's temperature sensor disappears. A marker file also restores it after a forced kill on the next start.

## Profiles

A profile stores lighting, LCD content and the fan curve. **Activate** applies it to every connected device. The built-in profiles change the lighting effect only: what the digits show (the chosen page, rotation and scrolling text) stays as you set it. A profile you save captures that too, and restores it.

- Built-in: *Silent*, *Balanced* (the default), *Gaming*, *Performance*.
- **Save current as profile** captures your current settings.
- Profile menu: duplicate, update with current settings, rename, export/import (`.tccprofile`), delete.

**Automation** (off by default) checks rules every 5 seconds. The first matching rule wins; when none match, your manually chosen profile returns. A rule has:
- a trigger: *program is running* (e.g. `game.exe`), *time of day* (ranges may cross midnight), or *idle for N minutes*;
- an action: *activate profile X* or *turn lights off*.

## Settings

- **Startup and window**:
  - Start with Windows (off / standard rights / full sensor access), start minimized.
  - Notification-area icon, and what the close button does (keep running in the notification area or exit).
  - Warn when TRCC is running.
- **Monitoring**: update interval, °C/°F.
- **Devices**: experimental LCD support, and the simulator (simulated LED controller style, simulated LCD panel and its resolution).
- **Data and logging**: verbose logging, open the settings or logs folder, reset settings (themes and profiles are kept, and a backup of the settings file is kept).
- **About**: version, license, third-party notices.

## Diagnostics

- **Environment**: version, Windows build, rights, PawnIO, portable mode, sensor sources, simulator, conflicting software.
- **Devices and command queues**: status and frame/command/error counters per device.
- **Live log** with level filter, text filter, pause and copy (copied text has personal data removed).
- **Rescan devices**, **Hardware report**.
- **Create support bundle**: a zip in the reports folder with the hardware report, sensor availability, sanitized settings, recent logs and crash reports. Your user name, computer name, email addresses and profile paths are replaced. USB serial numbers are removed unless you tick the box. Nothing is uploaded; review the zip before sharing it.

## Notification-area icon

Left-click opens the window. Right-click for: Open, Profile ▸ (switch profile), Lights off/on, Hardware monitor, Diagnostics, Exit.

## Command-line switches

| Switch | Effect |
|---|---|
| `--minimized` | Start in the notification area (used by *Start with Windows*). |
| `--exit` | Ask a running instance to shut down cleanly. |
| `--uninstall-cleanup` | Used by the uninstaller: closes a running instance and removes the per-user start-up entry. |

## Troubleshooting

| Symptom | What to do |
|---|---|
| LED controller shows *Connected* but the LEDs do nothing | Close TRCC; *Device Manager → Reconnect*. If it was freshly plugged in, wait 2 seconds. |
| *Identified from cache* | Normal. The controller may answer the identification request only once per power cycle, so the stored result is used. |
| Wrong layout on the digits | *Device Manager → Model override*, then report the PM byte shown in Details. |
| CPU temperature `--` | *Hardware Monitor → Install PawnIO driver*, then *Restart with full sensor access*. |
| CPU temperature on the digits differs from another program | Programs show different CPU sensors. The digits show the motherboard's CPU socket sensor by default, like TRCC; if the choice says *not found*, they show the package. Pick another reading under *RGB Lighting → CPU temperature reading*. |
| Temperature on the digits jumps around | Raise *RGB Lighting → Smooth readings* (for example to 20–30 s). Home and Hardware Monitor show each reading as measured, so they can differ from the digits by a few degrees. To see how much your sensors swing, `tcc-diag sensor-log --seconds 90` (run as administrator for CPU temperature) records every temperature once a second to a CSV file. |
| PawnIO install stays on *Waiting for Windows permission, then installing…* after you approved the prompt | Another program's driver operation is stuck and Windows is holding the install behind it (seen with a VPN client removing its adapter). Close the dialog, restart Windows, then install again, before connecting the VPN. See [DRIVERS_AND_PERMISSIONS.md](DRIVERS_AND_PERMISSIONS.md). |
| LCD listed but *driver not suitable* | Its WinUSB driver binding is missing; this app does not install drivers. |
| LCD SCSI panel *needs administrator rights* | Restart with full sensor access. |
| Anything else | *Diagnostics → Create support bundle* and attach it to a bug report. |

## Data locations

| What | Installed | Portable |
|---|---|---|
| Settings, themes, profiles, media | `%APPDATA%\ThermalrightControlCenter` | `Data\` next to the exe |
| Logs, crash reports, reports, caches | `%LOCALAPPDATA%\ThermalrightControlCenter` | `Data\` next to the exe |
