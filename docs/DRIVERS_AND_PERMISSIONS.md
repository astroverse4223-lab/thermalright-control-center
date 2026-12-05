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

CPU temperature lives in model-specific registers, and motherboard fans in the Super I/O chip. Only kernel-mode code can read these. Since Windows 11 24H2 the old WinRing0 driver is blocked as vulnerable. LibreHardwareMonitor now uses **PawnIO**, a signed driver that runs small verified modules. This application does not bundle or install PawnIO; install it yourself from its website if you want these sensors.

## Running with full sensor access

- **Once:** *Hardware Monitor → Restart with full sensor access* (UAC prompt).
- **At every sign-in:** *Settings → Start with Windows → On, with full sensor access*. This creates a Task Scheduler entry (`Thermalright Control Center (elevated start-up)`) that starts the app with highest privileges at logon, without a UAC prompt each time. Creating or removing it needs an elevated instance once. Choose *Off* while elevated to remove it.

## Original Thermalright software

TRCC is never modified, stopped or uninstalled. If it is running, both programs compete for the same USB device, so the app shows a warning (it can be turned off in Settings). Close TRCC before using this application.

## Uninstalling

The uninstaller asks a running instance to close, then removes the per-user *Start with Windows* entry. An elevated start-up task can only be removed with administrator rights: set *Start with Windows* to *Off* from an elevated instance before uninstalling, or delete the task in Task Scheduler. Settings, themes and profiles in `%APPDATA%\ThermalrightControlCenter` are kept, so a later reinstall picks them up. Delete that folder by hand for a clean removal.
