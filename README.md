# Thermalright Control Center

A native Windows application for Thermalright coolers: LED digital displays, LCD screens, hardware monitoring, lighting, fan curves and profiles. Built with C#/.NET 10 and WinUI 3. No browser engine and no background service.

> Independent open-source project. Not affiliated with or endorsed by Thermalright. It does not modify, replace or uninstall Thermalright's own TRCC software or any driver.

**Status: 0.9.4 preview.** What has been verified on real hardware and what has not is listed in [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md). In short:

| Area | Status |
|---|---|
| LED digital-display controllers (USB `0416:8001`) | **Verified on a Magic Qube**: identification, 65-LED frame streaming, live readouts. Other models on the same controller are implemented from documentation and untested. |
| LCD screens (SCSI, HID type 2, F5, LY families) | Implemented from published protocol documentation and tested against simulated firmware. **Not yet verified on a real panel**, so they sit behind *Settings → Experimental LCD support*. |
| Hardware monitoring | Works. CPU temperature/power and motherboard fans need administrator rights plus the PawnIO driver (a Windows restriction). Missing sensors show as `--`, never as invented values. |
| Fan control | Implemented with layered safety checks. It only acts on motherboard headers that pass a write-and-read-back test, which requires administrator rights and PawnIO. |

## Features

- **Device manager**: passive USB discovery. Only identified devices receive their documented commands. Shows driver binding, model, LED count and command-queue statistics, with reconnect and identify actions.
- **RGB lighting**: static, breathing, colour cycle, rainbow, and temperature- or load-linked effects. Supports per-zone settings, brightness and speed, plus live CPU/GPU readouts on the digit displays, rotating through pages or staying on the one you choose, and your own scrolling text message on the Magic Qube.
- **LCD Studio**: a theme designer with drag/resize widgets for sensors, text, clock, bars, gauges, history graphs, images and shapes. It has undo/redo, grid snapping and a real-resolution preview. A media player handles images, animated GIF/WebP and video (MP4, MOV, AVI, WMV, WebM and MKV through Windows Media Foundation, subject to the codecs installed) with trim, loop, rotation, fit, zoom and brightness.
- **Theme library**: five starter themes, with duplicate, import and export (`.tcctheme`; imports are validated against path traversal and oversized content).
- **Hardware monitor**: CPU, GPU, RAM, storage, motherboard and fan sensors via LibreHardwareMonitor plus Windows counters, with 60-second sparklines and a raw sensor browser.
- **Fan control**: curve editor with presets, hysteresis, ramp limiting, minimum duty, a pump floor and an emergency temperature.
- **Profiles and automation**: Silent, Balanced, Gaming and Performance profiles plus your own. Rules can switch profile when a program is running, at a time of day, or when you are idle.
- **Background operation**: notification-area icon, start with Windows, single instance, and sleep/resume handling. On a crash the app writes a report and restores fan control to the BIOS.
- **Diagnostics**: live log, a hardware report, and a support bundle with personal data removed.
- **Simulator**: simulated LED and LCD devices for trying the app without hardware, always labelled as simulated.

## Install

Download one of these from the [Releases page](https://github.com/astroverse4223-lab/thermalright-control-center/releases) (these are preview releases):

- **Installer** (`ThermalrightControlCenter-<version>-x64.msi`): installs for the current user under `%LOCALAPPDATA%\Programs` without administrator rights, and adds a Start menu entry.
- **Portable** (`ThermalrightControlCenter-<version>-x64-portable.zip`): extract and run `ThermalrightControlCenter.exe`. Settings stay in a `Data` folder next to it. Includes `tcc-diag.exe` and the documentation.
- **Single executable** (`ThermalrightControlCenter-<version>-x64.exe`): one file, nothing to install or extract. Settings are stored in your user profile, like the installed version. The first start takes a few seconds longer while it unpacks to a temporary folder.

All three are self-contained: no .NET runtime or Windows App SDK installation is needed. Requires Windows 10 version 2004 (build 19041) or newer, x64. Tested on Windows 11; Windows 10 is supported by the build settings but has not been tested.

Settings live in `%APPDATA%\ThermalrightControlCenter`, logs and caches in `%LOCALAPPDATA%\ThermalrightControlCenter`. Updates and uninstalls keep them.

Close the original Thermalright software (TRCC) while using this application. Two programs talking to the same USB device will interfere with each other. The app warns you if TRCC is running.

### Full sensor access (optional)

Windows only lets kernel drivers read CPU temperature and motherboard fan sensors. To see them:

1. Install the [PawnIO](https://pawnio.eu) driver (signed; used by LibreHardwareMonitor). *Hardware Monitor → Install PawnIO driver* downloads the official installer, checks that it is exactly the expected file, and runs it after Windows asks for permission. You can also install it yourself from its website.
2. Go to *Hardware Monitor → Restart with full sensor access*, or for every sign-in, *Settings → Start with Windows → with full sensor access*.

Details: [docs/DRIVERS_AND_PERMISSIONS.md](docs/DRIVERS_AND_PERMISSIONS.md).

## Documentation

- [User guide](docs/USER_GUIDE.md)
- [Compatibility and verification status](docs/COMPATIBILITY.md)
- [Drivers and permissions](docs/DRIVERS_AND_PERMISSIONS.md)
- [Architecture](docs/ARCHITECTURE.md)
- [LCD protocol notes](docs/LCD_PROTOCOL_NOTES.md)
- [Development checklist](docs/CHECKLIST.md)

## Building from source

Requirements: the .NET 10 SDK (Visual Studio is not required). Everything else is restored from NuGet.

```powershell
dotnet build ThermalrightControlCenter.slnx          # all projects
dotnet test  ThermalrightControlCenter.slnx          # unit, protocol, device and integration tests (no hardware needed)
dotnet run --project src/TCC.App                     # run the application
./installers/build-release.ps1                       # MSI, portable zip and single exe into artifacts/
```

`tcc-diag.exe`, a command-line diagnostic tool, ships next to the application:

```
tcc-diag scan                 passive USB scan (no commands sent)
tcc-diag report [--out dir]   hardware report (markdown + JSON)
tcc-diag identify             handshake with identified LED controllers
tcc-diag sensors              sensor availability
tcc-diag sensor-log           every temperature once a second to a CSV file (--seconds N)
tcc-diag theme-render         render the starter themes to PNG
```

## Credits and license

Copyright © 2026 TCC Project. Licensed under the **GNU General Public License v3.0 or later**; see [LICENSE](LICENSE).

The device protocol knowledge comes from the reverse-engineering work of the [thermalright-trcc-linux](https://github.com/Lexonight1/thermalright-trcc-linux) project (GPL-3.0). This is an independent C# implementation of the documented protocols. Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

To rebrand the product, change `ProductInfo` in `src/TCC.Core/ProductInfo.cs` and `<Product>` in `Directory.Build.props`.
