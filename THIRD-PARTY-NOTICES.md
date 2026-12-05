# Third-party notices

Thermalright Control Center is licensed under the GNU General Public License v3.0 or later (see `LICENSE`). It ships with and uses the components below, each under its own license. License data comes from each package's NuGet metadata at the version listed.

## Protocol research

| Project | License | Use |
|---|---|---|
| [thermalright-trcc-linux](https://github.com/Lexonight1/thermalright-trcc-linux) | GPL-3.0 | Documentation of the USB protocols (LED HID, SCSI, HID type 2/3, LY bulk), device IDs and LED layouts. This project contains an independent C# implementation and is itself GPL-3.0-or-later. |

## Libraries redistributed with the application

| Component | Version | License | Source |
|---|---|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| BlackSharp.Core (LibreHardwareMonitor dependency) | 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit (LibreHardwareMonitor dependency) | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD (LibreHardwareMonitor dependency) | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp (LibreHardwareMonitor dependency) | 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp |
| SkiaSharp (+ native assets) | 4.159.0 | MIT | https://github.com/mono/SkiaSharp |
| Vortice.MediaFoundation, Vortice.DirectX | 3.8.3 | MIT | https://github.com/amerkoleci/Vortice.Windows |
| Vortice.Mathematics | 2.1.0 | MIT | https://github.com/amerkoleci/Vortice.Mathematics |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | MIT | https://github.com/SharpGenTools/SharpGenTools |
| H.NotifyIcon, H.NotifyIcon.WinUI, H.GeneratedIcons.System.Drawing | 2.4.1 | MIT | https://github.com/HavenDV/H.NotifyIcon |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | https://github.com/CommunityToolkit/dotnet |
| Serilog | 4.4.2 | Apache-2.0 | https://serilog.net |
| Serilog.Extensions.Logging | 10.0.0 | Apache-2.0 | https://github.com/serilog/serilog-extensions-logging |
| Serilog.Sinks.File | 8.0.0 | Apache-2.0 | https://github.com/serilog/serilog-sinks-file |
| Microsoft.Extensions.* (Logging, DependencyInjection, Options, Primitives) | 10.0.0 | MIT | https://github.com/dotnet/runtime |
| System.Management, System.IO.Ports, System.Drawing.Common, System.CodeDom, Microsoft.Win32.SystemEvents | 10.x | MIT | https://github.com/dotnet/runtime |
| .NET runtime (self-contained) | 10.0 | MIT | https://github.com/dotnet/runtime |
| Mono.Posix.NETStandard | 1.0.0 | MIT (Mono) | https://github.com/mono/mono |
| Microsoft Windows App SDK (WinUI 3, self-contained) | 2.7.0 | Microsoft Software License Terms (redistributable) | https://github.com/microsoft/windowsappsdk |
| Microsoft Edge WebView2 SDK (Windows App SDK dependency; not used by this app) | 1.0.3719.77 | BSD-style (Microsoft) | https://aka.ms/webview |

### Notes

- **MPL-2.0 components** are used unmodified. Their source code is available at the URLs above.
- **Apache-2.0 components**: the full license text is at https://www.apache.org/licenses/LICENSE-2.0. No NOTICE files accompany the versions used.
- **Windows App SDK**: the Microsoft UI framework the application runs on, redistributed under Microsoft's license terms as the self-contained platform runtime. This project treats it as a System Library in the sense of GPLv3 section 1. It is not part of the application's own source code.

## Build-time only (not redistributed)

| Component | License |
|---|---|
| WiX Toolset 5 (installer build) | MS-RL |
| xunit, Microsoft.NET.Test.Sdk (tests) | Apache-2.0 / MIT |
| Microsoft.Windows.SDK.BuildTools | Microsoft Software License Terms |

## Optional, installed separately by the user

| Component | Notes |
|---|---|
| [PawnIO](https://pawnio.eu) | Signed kernel driver by namazso, used by LibreHardwareMonitor for CPU temperature and motherboard (Super I/O) sensors. It is not bundled or redistributed. The application detects whether it is installed and, only when the user asks, downloads the official installer from the publisher's GitHub release and runs it after verifying its SHA-256. The installer's licence is the publisher's (freeware); the driver source is GPL-2.0. |
