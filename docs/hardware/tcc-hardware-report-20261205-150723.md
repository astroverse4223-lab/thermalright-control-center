# Thermalright Control Center — Hardware Diagnostic Report

- Generated: 2026-12-05 15:07:23 -06:00
- Application version: 0.9.0-preview
- Operating system: Microsoft Windows NT 10.0.26300.0
- Running elevated: no
- Thermalright candidates found: 1

## 0416:8001 — Magic Qube

| Property | Value |
|---|---|
| USB VID:PID | 0416:8001 |
| Protocol family | HidLed |
| Detection confidence | Confirmed — Known LED controller id with a vendor-defined HID collection using 64-byte input/output reports. |
| Support level | implemented from documentation but not yet verified on hardware |
| Catalog products | PA120 DIGITAL, AX120 DIGITAL, AK120 DIGITAL, Phantom Spirit 120 Digital EVO, Assassin X 120R Digital ARGB, Peerless Assassin 120 Digital ARGB White, HR10 2280 PRO Digital, Frozen Horizon/Magic PRO, LC/LF series, Magic Qube |
| Bus-reported name | CH32x035 |
| Windows name | USB Input Device |
| Manufacturer string | wch.cn |
| Product string | CH32x035 |
| Serial string | 0123456789 |
| Device release | 0x0100 |
| USB version / speed | USB 1.1, Full (12 Mbit/s) |
| Max power | 70 mA |
| Driver | HidUsb — Windows inbox HID driver (HidUsb). No extra driver needed. |
| Driver version | 10.0.26100.9974 (Microsoft) |
| Location | PCIROOT(0)#PCI(1400)#USBROOT(0)#USB(13) |
| Identification | OK: Magic Qube [MAGIC_QUBE], PM=0xD0 SUB=0x00 |
| LED count / zones | 65 LEDs, 4 zone(s) |
| Display resolution | Not applicable (segment/LED display, no pixel panel) |
| Raw handshake reply | DCDDAA0100D0D0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000 |

**Interfaces and endpoints**

- Interface 0 (alt 0): class HID sub 0x00 proto 0x00, HID report descriptor 34 bytes
  - EP 0x01 OUT Interrupt, max packet 64, interval 1
  - EP 0x82 IN  Interrupt, max packet 64, interval 1

**HID collections**

- Usage page 0xFF00 usage 0x0001; input 65 B, output 65 B, feature 0 B (lengths include the report-id byte) ← control channel

## Notes
- The scan is passive: it reads Windows Plug and Play properties, HID capabilities and standard USB descriptors only.
- Identification sent the documented 64-byte LED handshake (DA DB DC DD, command 0x01) to High-confidence LED controllers only.
