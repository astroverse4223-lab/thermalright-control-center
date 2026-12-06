# Development checklist

Status legend: ✅ done and tested · 🟡 implemented, tested in simulation only (not on real hardware) · ⬜ not done · ❌ not possible on the development PC

Development PC: Intel i9-9900K, RTX 3060 Ti, ASUS TUF Z390-PRO GAMING, Windows 11 build 26300, standard user, no PawnIO. Thermalright hardware attached: **Magic Qube** LED controller (`0416:8001`) only.

## Phase 1: Research and hardware discovery
- ✅ Reviewed the thermalright-trcc-linux reverse-engineering documentation (LED, LCD, SCSI, bulk protocols; GPL-3.0, credited). This project is an independent C# implementation.
- ✅ Passive USB discovery: PnP tree, HID capabilities, cached USB descriptors (no vendor commands)
- ✅ Identified the connected hardware: **Magic Qube** (`0416:8001`, CH32x035, header `DC DD AA 01`, PM `0xD0`)
- ✅ Diagnostic report (`tcc-diag report`; in-app *Hardware report*); see `docs/hardware/`
- ✅ Compatibility matrix: [COMPATIBILITY.md](COMPATIBILITY.md)
- ❌ Pixel LCD: none attached, so LCD protocols are verified against simulated firmware only

## Phase 2: Foundation
- ✅ .NET 10 solution, central package management, shared build props, renameable product identity (`ProductInfo`)
- ✅ WinUI 3 shell (Windows App SDK 2.7, unpackaged, self-contained)
- ✅ Composition root (`AppCore`) with service classes; Serilog structured logging (rolling files + in-memory live log)
- ✅ Device abstractions (`IThermalrightDevice`, `ILedDevice`, `ILcdDevice`, transports)

## Phase 3: Hardware communication
- ✅ Win32 HID transport, overlapped I/O with hard timeouts
- ✅ Serialized per-device command queue (ordered commands, frame coalescing, minimum frame gap, statistics)
- ✅ HID LED protocol: handshake, PM/SUB model registry, wire remap, chunking (verified on the Magic Qube)
- ✅ Handshake cache fallback (the controller sometimes answers once per power cycle)
- ✅ Device manager: event-driven hot-plug, reconnection with back-off, multiple devices, simulator
- 🟡 LCD families: SCSI, HID type 2, F5 (HID type 3), LY/LY1, JPEG panels; experimental flag, off by default
- 🟡 WinUSB and SCSI pass-through transports (code paths exercised only with simulated firmware)
- ⬜ ChiZhu raw bulk LCD (`87AD:70DB`): no verified documentation; detected but never written to

## Phase 4: LCD Studio
- ✅ Rendering pipeline: rotation, fit/fill/stretch/centre, zoom/offset, brightness, RGB565 and JPEG (size-limited)
- ✅ Images, animated GIF/WebP; video through Media Foundation with trim/loop/frame skipping
- ✅ Theme model (8 widget types, polymorphic JSON, schema version), five starter themes, theme library
- ✅ Designer: drag/resize/nudge, snapping, layers, undo/redo (Ctrl+Z/Y), save (Ctrl+S), real-resolution preview
- ✅ `.tcctheme` export/import with validation (traversal, size, entry count, extension allow-list)
- 🟡 Sending to a real panel (verified end to end with the simulated F5 panel: 85/85 frames delivered)

## Phase 5: Monitoring, lighting and fans
- ✅ LibreHardwareMonitor + Windows counters; unavailable sensors shown as `--` with the reason and remedy
- ✅ Storage temperature is the hottest measured drive reading. NVMe drives also report fixed "Warning Temperature" and "Critical Temperature" limits as sensors; before 0.9.4 the storage temperature took them and showed the owner's 38 °C Toshiba NVMe at 81 °C, its critical limit. They are now left out. Tested on the owner's recorded drive values (SanDisk SATA 42 °C, Toshiba NVMe 38 °C with limits 77/81, Seagate HDD 32 °C → 42 °C) and in the installed build with full sensor access (44 °C)
- ✅ LED effects engine: static, breathing, colour cycle, rainbow, temperature/load-linked, off; per-zone; brightness; speed
- ✅ Magic Qube segment renderer with rotating metric pages (streaming verified on hardware, 0 errors)
- 🟡 Other LED layouts (AX120, PA120, AK120, LC1, LC2, LF8/10/11/12/13/15/25, CZ1): implemented, unverified
- ✅ Visual confirmation by the owner that the Magic Qube's LED output looks correct (2026-12-05)
- ✅ Scrolling text on the Magic Qube: a marquee across the two digits as a rotation page lasting one pass, with speed and a seven-segment alphabet. Tested (steps, timing, rotation, settings) and streamed live to the cube with the app preview checked frame by frame. It reuses the digit segment mapping the owner confirmed; the letters themselves have not yet been checked by eye on the cube
- ✅ Home and Lighting pages name the reading currently on the digits (verified with the cube)
- ✅ *Digits show*: rotate through the ticked pages, or stay on one chosen page (including the scrolling text, which then repeats). Tested through the controller on a test clock (all four readings, unavailable sensor, unknown page id, switching back to rotation)
- ✅ *CPU temperature reading*: motherboard CPU socket sensor (default, what TRCC shows), package, or average of the cores, for the digits and CPU-linked colors; both extra readings are also monitor metrics for widgets. TRCC's own code (read from the installed copy) prefers HWiNFO's motherboard "CPU" sensor, then the package. The socket sensor is taken only from a channel LibreHardwareMonitor names "CPU", or on ASUS boards with a Nuvoton NCT67xx chip and no LibreHardwareMonitor table, channel 1 (CPUTIN); anything else falls back to the package. Tested through the controller and the sensor picker (fallbacks, labelled channels, implausible values). Found on the owner's ASUS TUF Z390-PRO GAMING (NCT6798D) by the installed build with full sensor access: socket 39.5 °C, core average 42.6 °C, package 49.0 °C at the same moment. ⏳ The digits on the cube have not yet been checked by eye with this reading
- ✅ *Smooth readings*: the digits and linked colors follow an exponentially smoothed value (time constant 15 s by default, 0 = off) that changes only when it has moved ¾ of a unit, against "the temperature jumps around". Tuned on a 90 s recording of the owner's i9-9900K (`tcc-diag sensor-log`): CPU package temperature 38–65 °C, raw display changes on 78 of 89 seconds by up to 23 °C; smoothed, 23 changes of 1–2 °C. That recording is a regression test. 0.9.3's 5 s average still changed on 64 of 89 seconds and was replaced
- ✅ Built-in profiles change the lighting only and keep each device's display choices (chosen page, rotation, scrolling text); the Lighting page reloads after a profile switch. Fixes the 0.9.2 report "only CPU ticked but it still rotates", where a profile switch had reset the pages behind a stale Lighting page
- ✅ Fan control safety design: global + per-channel opt-in, write test, elevation, GPU excluded, emergency 100 %, ramp/hysteresis, pump floor, BIOS restore on exit/crash/suspend/sensor loss, kill marker
- 🟡 Fan curves on real headers: with PawnIO installed and administrator rights, the write test passed on three headers of the development PC's NCT6798D (2026-12-05); a curve has not yet been run on them. Without admin + PawnIO the app stays read-only (verified)
- 🟡 PawnIO driver installation on request (*Hardware Monitor → Install PawnIO driver*): the real download of the official 2.2.0 installer through the app's code was verified (size, SHA-256, valid namazso signature); exit-code handling, declined prompt, tampered file and file locking are tested with a stand-in installer. First real run (2026-12-05): the owner approved the prompt and the installer copied its files, then waited because Windows was blocked by another program's stuck device removal (Surfshark's devcon.exe). Since 0.9.2 the dialog can be closed while it waits, explains the delay after 30 s, and refuses to start a second installer (verified live). After a Windows restart the driver was installed and is used by the app. The installer then answered a repeat install with code 183 (already exists), which 0.9.3 reports as installed when Windows confirms the driver is registered

## Phase 6: Application experience
- ✅ All 10 pages (Home, Device Manager, LCD Studio, Theme Library, Hardware Monitor, RGB Lighting, Fan Control, Profiles, Settings, Diagnostics); screenshots checked on real hardware and with the simulator
- ✅ Profiles (4 built-in + user) and automation (process, time of day incl. overnight, idle; first match wins)
- ✅ Notification-area icon, start minimized, close-to-tray, single instance, `--exit`
- ✅ Start with Windows: per-user Run entry; elevated variant via scheduled task (requires admin once)
- ✅ Crash recovery: session marker, crash reports, Home notice (verified after a forced kill)
- ✅ Settings persistence: atomic writes + backup, preserved across upgrade and uninstall (verified with the MSI)
- ✅ Diagnostics centre: live log, hardware report, redacted support bundle
- ✅ Background cost: 3.6 % of one core (0.22 % of the CPU) and ~225 MB steady state in the tray; page refresh and previews pause while hidden
- 🟡 Sleep/resume: suspend/resume handlers implemented (devices closed, fans restored, reconnect on resume); not exercised with a real sleep cycle

## Phase 7: Validation
- ✅ Automated tests (four projects; see below)
- ✅ Hardware validation on the Magic Qube: identification, streaming, reconnect, multiple restarts
- ✅ Simulator validation: simulated LED + LCD side by side with real hardware, labelled everywhere
- ✅ Clean shutdown (`--exit` in 0.7 s; no crash marker left)

## Phase 8: Release
- ✅ Portable zip (`portable.txt` → `Data\` next to the exe), tested on this PC
- ✅ Single-file executable (one 100 MB exe, unpacks itself on first start), tested on this PC
- ✅ Per-user MSI (WiX 5, no UAC prompt, Start menu shortcut, closes a running instance, removes the start-up entry on uninstall), tested: install, run, upgrade over a running instance, uninstall
- ✅ Documentation: README, user guide, compatibility, drivers and permissions, architecture, third-party notices
- ⬜ Code signing (needs a certificate; unsigned builds show a SmartScreen warning)

## Tests
Latest run (`dotnet test ThermalrightControlCenter.slnx`, 2026-12-05): **831 passed, 0 failed, 2 skipped**. No test touches real USB devices; they use simulated firmware, scripted transports and fake scanners.

| Project | Passed | Skipped | Covers |
|---|---|---|---|
| TCC.Core.Tests | 271 | 0 | colour, USB ids, device catalog, seven-segment encoding and scrolling text, all 13 layouts, effects, metric formatting, history |
| TCC.Protocols.Tests | 284 | 0 | LED handshake/identification/cache, packets and chunking, command queue; LCD SCSI/HID2/F5/LY/RGB565/JPEG |
| TCC.Device.Tests | 20 | 0 | HidLedDevice end to end over simulated firmware, unplug/reconnect, DeviceManager with simulator |
| TCC.Integration.Tests | 256 | 2 | composition, themes and import security, starter themes, fan engine/controller, automation, profiles, settings, diagnostics redaction, scrolling-text timing, PawnIO download/verification/install flow (stand-in installer), runtime wiring with simulated devices |

Skipped on purpose:
- A time rule with start = end: currently never matches ("all day" or "never" is a product decision).
- AppCore started end to end: it always builds the real USB scanner, which would handshake the attached controller. The same wiring is tested with a fake scanner instead.

Defects found by the tests and fixed: shape "no fill" lost on save; uptime shown in hours instead of seconds; e-mail redaction order; USB serials leaking through device paths in support bundles; frame cancellation able to crash the device thread; event-handler leaks; incomplete automation rule blocking later rules; sensor-source list race; null sections in settings/profile files preventing start-up; history clear; duplicate bundle names; LF25 decoration strip not driven; LED probe cache ignoring the test path override.

Known open items: a cancelled LED connect leaves the device faulted until the next automatic retry; support bundles over-redact user names that are ordinary words (privacy-safe).
