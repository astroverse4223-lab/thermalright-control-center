# Drivers and permissions

The application runs as a standard user by default and installs no services and no drivers. It never changes, replaces or removes an existing driver.

## What needs what

| Feature | Standard user | Needs administrator rights | Needs an extra driver |
|---|---|---|---|
| LED controllers (`0416:8001`) | ✅ | | none (Windows inbox HID driver) |
| LCD over WinUSB (HID type 2, F5, LY) | ✅ | | WinUSB binding, normally installed by Thermalright's TRCC |
| LCD over SCSI (`87CD:70DB`, `0402:3922`) | | ✅ Windows only allows SCSI pass-through from elevated processes | none (inbox mass-storage driver) |
| GPU sensors, CPU load, RAM | ✅ | | none |
| CPU temperature and power, motherboard sensors | | ✅ | [PawnIO](https://pawnio.eu) |
| Fan control | | ✅ | PawnIO |

## Why administrator rights for CPU temperature?

CPU temperature lives in model-specific registers, and motherboard fans in the Super I/O chip. Only kernel-mode code can read these. Since Windows 11 24H2 the old WinRing0 driver is blocked as vulnerable. LibreHardwareMonitor now uses **PawnIO**, a signed driver that runs small verified modules.

## Installing PawnIO

PawnIO is not bundled with this application (its installer is freeware by namazso, not open source). There are two ways to install it:

- **From the app:** *Hardware Monitor → Install PawnIO driver* (also in *Settings*). Nothing happens until you confirm. The app then:
  1. downloads the official PawnIO 2.2.0 installer from the publisher's GitHub release (`github.com/namazso/PawnIO.Setup`);
  2. checks its size and SHA-256 (`1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032`, the same value GitHub and winget publish), and deletes it without running it if either differs;
  3. runs it with its unattended switches (`-install -silent`). Windows asks for administrator permission; declining changes nothing. The file stays locked against changes until the installer finishes, then it is deleted.

  If the installer reports that Windows must restart, restart before continuing.

  **If it never finishes:** Windows installs and removes drivers one at a time. If another program's driver operation is stuck, the PawnIO installer waits behind it indefinitely. One case seen in practice was a VPN client removing its virtual network adapter. The dialog can be closed while it waits; the installer keeps running, and *Hardware Monitor* shows when PawnIO is ready. To clear it, restart Windows, then choose *Install PawnIO driver* again (before connecting the VPN, if one was involved). The app never starts a second installer while one is still running.
- **Yourself:** download it from [pawnio.eu](https://pawnio.eu), or run `winget install namazso.PawnIO`.

To remove PawnIO, use Windows *Settings → Apps → Installed apps → PawnIO*. Uninstalling this application leaves PawnIO installed, because other programs (LibreHardwareMonitor, FanControl and others) may use it.

After installing PawnIO, the app still needs administrator rights to use it (next section).

## Running with full sensor access

- **Once:** *Hardware Monitor → Restart with full sensor access* (UAC prompt).
- **At every sign-in:** *Settings → Start with Windows → On, with full sensor access*. This creates a Task Scheduler entry (`Thermalright Control Center (elevated start-up)`) that starts the app with highest privileges at logon, without a UAC prompt each time. Creating or removing it needs an elevated instance once. Choose *Off* while elevated to remove it.

## Original Thermalright software

TRCC is never modified, stopped or uninstalled. If it is running, both programs compete for the same USB device, so the app shows a warning (it can be turned off in Settings). Close TRCC before using this application.

## Uninstalling

The uninstaller asks a running instance to close, then removes the per-user *Start with Windows* entry. An elevated start-up task can only be removed with administrator rights: set *Start with Windows* to *Off* from an elevated instance before uninstalling, or delete the task in Task Scheduler. Settings, themes and profiles in `%APPDATA%\ThermalrightControlCenter` are kept, so a later reinstall picks them up. Delete that folder by hand for a clean removal.
