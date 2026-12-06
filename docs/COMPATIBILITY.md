# Compatibility and verification status

The application never claims more than has been tested. Each device family is in one of four states:

- **Hardware-verified**: tested on a real device and recorded in the source (`KnownDevices.HardwareVerifiedLedModels`); the app shows a green *Hardware-verified* badge.
- **Implemented, unverified**: implemented from the published protocol documentation and covered by tests against simulated firmware, but never run on a real unit. LED models show an *Unverified model* notice. LCD families stay off until *Settings → Experimental LCD support* is enabled.
- **Not implemented**: detected and listed, but no commands are ever sent.
- **Unknown**: any other USB device, which is ignored.

Detection is passive. It reads the Windows device tree, the HID capability tables and the cached USB descriptors. Only a device whose USB ID, interface layout and driver all match a known family receives its documented handshake.

## LED digital-display controllers: `0416:8001` (HID, inbox driver)

| Model (from the handshake PM byte) | LEDs | State |
|---|---|---|
| **Magic Qube** | 65 | **Hardware-verified, 2026-12-05.** Verified so far: handshake (header `DC DD AA 01`, PM `0xD0`), cached re-identification when the handshake goes unanswered, continuous 65-LED frame streaming with 0 errors, live segment pages, and the LED output visually confirmed correct by the owner. |
| AX120 Digital | 30 | Implemented, unverified |
| PA120 Digital (Peerless Assassin / Phantom Spirit Digital) | 84 | Implemented, unverified |
| AK120 Digital | 64 | Implemented, unverified |
| LC1 | 31 | Implemented, unverified |
| LF8 / LF15 | 93 | Implemented, unverified |
| LF25 (LF8 controller reporting sub-model 1: LF8 readout plus a 77-LED decoration strip) | 170 | Implemented, unverified |
| LF12 | 124 | Implemented, unverified |
| LF10 | 116 | Implemented, unverified |
| LF11 | 38 | Implemented, unverified |
| LF13 (lighting only) | 62 | Implemented, unverified |
| CZ1 | 18 | Implemented, unverified |
| LC2 (clock) | 61 | Implemented, unverified |

The controller sometimes answers the identification handshake only once per power cycle (on other occasions it answered on every start). The application caches the result per USB port, so restarts and reconnects work without replugging either way. If a model is misidentified, *Device Manager → Model override* selects the layout manually.

**Lighting effects:** every effect (static, breathing, colour cycle, rainbow, temperature-linked, load-linked, off) is computed by the application and sent as a complete per-LED colour frame. The controller has no effect engine of its own. Every effect therefore uses the same, verified frame path. On the Magic Qube the owner confirmed by eye that the LED output looks correct. Other models' wire orders come from documentation and are unverified.

## LCD screens

| USB ID | Family | Transport and driver | State |
|---|---|---|---|
| `87CD:70DB`, `0402:3922` | SCSI LCD (Frozen Vision V2, Core Vision, Elite Vision, Frozen Warframe…) | SCSI pass-through on the inbox USB mass-storage driver. **Needs administrator rights** (a Windows rule for SCSI pass-through). | Implemented, unverified |
| `0416:5302` | HID type 2 (USBDISPLAY) | WinUSB (driver installed by Thermalright's software) | Implemented, unverified |
| `0416:5406`, `0418:5303`, `0418:5304` | HID type 3 / F5 (incl. Taran Arms) | WinUSB | Implemented, unverified |
| `0416:5408`, `0416:5409` | LY / LY1 bulk (Trofeo Vision 9.16) | WinUSB | Implemented, unverified |
| `87AD:70DB` | ChiZhu raw bulk | none | Not implemented (no verified documentation) |

All LCD families are tested against simulated firmware: 169 protocol tests covering the handshake, frame encoding (RGB565 byte order, rotation, JPEG size limits), chunking and acknowledgement handling. None has run on a real panel, because none was attached to the development machine.

**Driver note:** the application never installs, replaces or removes drivers. HID type 2, F5 and LY panels are reachable only if their WinUSB binding already exists, normally installed by Thermalright's TRCC. If it is missing, Device Manager reports *driver not suitable* and leaves the device alone.

## Hardware monitoring

Sensors come from LibreHardwareMonitor 0.9.6 plus Windows performance counters.

| Sensor | Standard user | Administrator + PawnIO |
|---|---|---|
| CPU load, RAM | ✅ | ✅ |
| CPU clock | ✅ (Windows) | ✅ |
| CPU temperature, CPU package power | ❌ shown as `--` | ✅ |
| NVIDIA / AMD GPU temperature, load, clock, memory, power, fan | ✅ | ✅ |
| Motherboard temperatures and fan/pump tachometers (Super I/O) | ❌ | ✅ (if the chip is supported by LibreHardwareMonitor) |
| Storage temperature | partial | ✅ |

Tested on: Intel Core i9-9900K, NVIDIA GeForce RTX 3060 Ti, ASUS TUF Z390-PRO GAMING, Windows 11 (build 26300), as a standard user.

## Fan control

Possible only when **all** of these hold:

1. The application runs with administrator rights and PawnIO is installed. Without them, Windows exposes no writable fan interface.
2. LibreHardwareMonitor reports a software-controllable header for your Super I/O chip.
3. That header passes the app's write test: it writes the current duty, reads back the mode and value, and returns control to the BIOS.
4. *Fan Control → Allow the application to control fans* is on, and the header is individually enabled.

GPU fans are shown read-only and are never written. On the development PC, with PawnIO installed and the app running with administrator rights, the write test passed on three headers of its NCT6798D chip (2026-12-05). A curve has not yet been run on real fan headers. Without those two conditions the app stays read-only, as verified on the same PC.
