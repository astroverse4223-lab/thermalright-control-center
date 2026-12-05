# LCD protocol notes

Status: **implemented from documentation, not verified on hardware.** No LCD was available while this was written. Every
family is exercised only against the simulated firmware in `src/TCC.Protocols/Simulation/`, which checks what the
sources document and nothing more. Expect corrections once real panels are tested.

## Sources

All protocol knowledge comes from the TRCC Linux project, GPL-3.0:
https://github.com/Lexonight1/thermalright-trcc-linux. That project reverse-engineered the original Windows software
(TRCC / USBLCD.exe / USBLCDNEW.exe). The files used were:

| Topic | Reference files |
|---|---|
| Panel tables (FBL/PM/SUB, rotation) | `src/trcc/core/protocol.py` (`FBL_PROFILES`, `_PM_TO_FBL_OVERRIDES`, `_FBL_192_BY_PM`, `_FBL_224_BY_PM`, `_PM_SUB_TO_FBL`, `ENCODE_ROTATIONS`) |
| SCSI | `doc/REFERENCE_TECHNICAL.md`, `dev/decompiler/AUDIT_SCSI.md`, `src/trcc/adapters/device/scsi_lcd.py` |
| HID type 2 | `doc/PROTOCOL_USBLCDNEW.md`, `src/trcc/adapters/device/hid_lcd.py` |
| F5 | `doc/PROTOCOL_USBLCDNEW.md`, `dev/decompiler/AUDIT_WIRE.md`, `src/trcc/adapters/device/_f5.py` |
| LY / LY1 | `doc/PROTOCOL_USBLCDNEW.md`, `doc/REFERENCE_TECHNICAL.md`, `dev/decompiler/AUDIT_WIRE.md`, `src/trcc/adapters/device/ly_lcd.py` |

The C# code is an independent implementation. It is credited in the XML doc comments of every protocol class.

There are two sources for most details: the decompiled vendor software ("vendor") and the Linux driver ("Python").
Where they disagree, the code follows the better-documented behavior and the disagreement is listed under
"Open questions".

## Shared model

**Panel identification.** Every family reports codes in its handshake, never a resolution. The codes map to a profile:

1. PM, then FBL (via the PM override tables).
2. FBL, then width, height, encoding and wire rotation (`LcdPanelCatalog`).

FBL 192 and FBL 224 are shared by several panels and are told apart by PM. A code that is not in the tables makes the
connect fail with a message that names the code. The reference falls back to a default size; this implementation
never guesses a resolution.

**Mode 2.** LY panels use the reference's raw-bulk "mode 2" path:

- The base FBL is 72 unless the PM is in the PM ladder.
- Frames are JPEG for every PM except 32 and 50.
- PM 50 is big-endian RGB565.
- PM 6 on a 480x480 panel adds 180 degrees.

**Canvas and rotation.**

- `ILcdDevice.Width`/`Height` are the logical canvas. `SubmitFrame` takes exactly that size in BGRA32 and never scales.
- The panel's base wire rotation is applied before encoding, clockwise by 0, 90, 180 or 270 degrees.
- RGB565 profiles rotate only if the FBL is a "rotate" profile.
- JPEG panels take their rotation from `ENCODE_ROTATIONS`. The default is 90; a SUB in an entry's alternate list
  selects the alternate base.
- `LcdDeviceOptions.ApplyWireRotation = false` disables this. User-selected orientation is not implemented.

**RGB565.**

- Formula: `((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3)`.
- Little-endian by default. Big-endian for FBL 49, 100 and 101, mode-2 PM 50, and SCSI identity '3'.

**JPEG.**

- Encoding is injected through `ILcdJpegEncoder`. No encoder ships with the protocol library.
- Output must be under 450,000 bytes and start with FF D8.
- Connecting to a JPEG panel without an encoder fails, and no frame is ever sent.

**Not implemented:**

- FBL 59: 640x172 with a row re-pack. The connect is refused.
- 87AD:70DB raw-bulk LCDs.

## SCSI: 87CD:70DB, 0402:3922 (`ScsiLcdProtocol`, `ScsiLcdDevice`)

**Transport.** USB mass storage. Commands go through `IOCTL_SCSI_PASS_THROUGH_DIRECT` (0x4D014) on the disk device.
This requires administrator rights.

**CDB.** 16 bytes: `command LE32 | 00 x 8 | data length LE32`. No checksum reaches the wire.

**Handshake:**

1. **Poll.** Command `0x000000F5`, data-in, 0xE100 bytes.
   - Reply byte 0 is the identity:

     | Identity | FBL | Panel |
     |---|---|---|
     | `'$'` | 36 | 240x240 |
     | `'2'` | 50 | 320x240, rotated 90 |
     | `'3'` | 51 | 320x240, big-endian on SCSI only |
     | `'d'` | 100 | 320x320, big-endian |
     | `'e'` | 101 | 320x320, big-endian |

   - If bytes 4..7 are `A1 A2 A3 A4`, the panel is still booting. Wait 3 s and poll again, up to 5 polls.
   - On Windows the poll is documented to complete with an OS timeout (error 121) while SCSI status is GOOD and the
     data was delivered. That data is accepted when it is not all zero.
2. **Settle.** Wait 1 s. The storage stack resets the link after the poll, and an init sent during the reset is lost.
3. **Init.** Command `0x000001F5`, data-out, 0xE100 zero bytes. Then wait 100 ms.

**Frames.** RGB565 is split into chunks. Each chunk uses command `0x000101F5 | (index << 24)`, data-out:

| Panel size | Chunk size | Chunks |
|---|---|---|
| Up to 76,800 pixels | 0xE100 | 240x240: 2 x 0xE100. 320x240: 0xE100, 0xE100, 0x9600. |
| More than 76,800 pixels | 0x10000 | 320x320: 3 x 0x10000, then 0x2000. |

The documented maximum is 4 chunks. More are refused, not invented.

**Errors.**

- ERROR_GEN_FAILURE is retried up to 3 times.
- Errors 55, 433, 1167 and 1617 raise `DeviceDisconnectedException`.
- A failed chunk raises `IOException`, which sets `LastError` but leaves the device connected.

**Open questions:**

- The vendor disables MCN media-status polling and serializes access with a single-owner semaphore. Neither is
  implemented. Windows' own polling of the disk might interfere.
- It is not verified whether the 1 s settle is needed on every Windows version.
- Identity bytes other than the five listed are refused, although the vendor may know more.

## HID type 2 ("H"): 0416:5302 (`HidType2LcdProtocol`, `HidType2LcdDevice`)

**Transport.** Raw bulk: OUT endpoint 0x02, IN endpoint 0x81, through WinUSB. Units that enumerate as HID can use
`HidReportBulkAdapter`, which sends consecutive 512-byte output reports.

**Handshake.**

- Host sends 512 bytes: `DA DB DC DD | 00 x 8 | 01 | 00 x 499`.
- Device replies with 512 bytes:
  - Magic `DA DB DC DD`.
  - `[4]` = SUB, `[5]` = PM.
  - `[12]` = 01 (status).
  - When `[16]` = 0x10, a serial is in `[20..35]`.
- The reply is valid when the magic matches and `[12]` = 1. PM and SUB are resolved through the panel tables.
- 3 attempts are made. Each waits 50 ms before the write and 200 ms after it, and there are 500 ms between attempts.

**Frame.** One packet, zero-padded to a multiple of 512:

```
DA DB DC DD | 02 00 | mode 00 00 (JPEG) / 01 00 (RGB565) | width LE16 | height LE16 | 02 00 00 00 | length LE32 | payload
```

- The RGB565 header always says 240x320, which is hard-coded in the vendor software.
- The JPEG header gives the logical panel size, even when the image is rotated 90 degrees. Example: 1280x480 with
  SUB 2.
- The original waits 1 ms between frames.

**Open questions:**

- **Write size.** The vendor writes the whole packet in one transfer. Python writes 512-byte pieces (reference issue
  #150). The default is one transfer; set `WriteChunkSize = 512` for the Python behavior.
- **Serial flag.** The vendor also requires `[16]` == 0x10 before accepting a reply. Python does not, and this code
  follows Python.
- **JPEG header size.** The header carrying logical rather than rotated dimensions follows Python. It is unverified.

## F5: 0416:5406, 0418:5303, 0418:5304 (`F5LcdProtocol`, `F5LcdDevice`)

**Transport.** Raw bulk: OUT endpoint 0x02, IN endpoint 0x81.

**Handshake.**

- Host sends 1040 bytes: `F5 00 01 00 BC FF B6 C8 | 00 x 4 | 00 04 00 00 | 00 x 1024`.
- Device replies with 1024 bytes:

  | Byte | Meaning |
  |---|---|
  | `[0]` = 0x36 | FBL 53, 320x240 RGB565 rotated 90, 153,600-byte payload |
  | `[0]` = 0x65 / 0x66 | FBL 100 / 101, 320x320 big-endian, 204,800-byte payload |
  | `[1]` | Undocumented |
  | `[10..13]` | Identifier, used as the serial |

- Other identity bytes are refused.

**Frame.**

- Host sends `F5 01 01 00 BC FF B6 C8 | 00 x 4 | length LE32 | payload` as one transfer.
- The device then answers with a 16-byte acknowledgement.
- A missing acknowledgement increments `MissedAcks` and sets `LastError`. It does not disconnect the device.

**Open questions:**

- **0418:5303/5304 over HID.** Their "type 3" HID-report path is unclear. Only the raw-bulk wire format is
  implemented. If these units enumerate as HID, `HidReportBulkAdapter` may or may not work; this is undocumented.
- **"ALi exchange" quirk** (reference issue #330). Some controllers need the acknowledgement read posted while the
  frame is still being written. This is not implemented: reads always follow the write.
- **Acknowledgement contents** are undocumented and are not checked.

## LY / LY1: 0416:5408 (LY), 0416:5409 (LY1) (`LyLcdProtocol`, `LyLcdDevice`)

**Variant differences:**

| | LY | LY1 |
|---|---|---|
| OUT endpoint | 0x09 | 0x02 |
| Handshake size | 2048 | 512 |
| Documented reply and ACK read | 512 | 511 |
| PM | 64 + `[20]`; values up to 3 read as 1 | 49 + `[20]` |
| SUB | `[22]` + 1 | `[22]` |
| Chunk byte 8 | 1 | 2 |
| Chunk padding | All-zero chunks up to a multiple of 4 | None |

The IN endpoint is 0x81 for both variants.

**Handshake.**

- Host sends `02 FF 00 00 00 00 00 00 01 00 00 00 00 00 00 00`, then zeros up to the handshake size.
- The reply is valid when `[0]` = 03, `[1]` = FF and `[8]` = 01. Bytes `[16..19]` are an identifier, used as the
  serial.
- PM and SUB are resolved through the mode-2 path.

**Frame.** The payload (JPEG, or RGB565 for PM 32 and 50) is split into 512-byte chunks:

```
01 FF | total payload LE32 | chunk data length LE16 (496, remainder in the last) | 01/02 | chunk count LE16 |
chunk index LE16 | 00 00 00 | 496 data bytes (zero-filled)
```

- The chunk count is `payload / 496 + 1`. An exact multiple of 496 therefore ends with an empty chunk.
- Chunks are written in 4096-byte transfers. LY's final transfer is 2048 bytes; LY1's final transfer is the remainder.
- A 512-byte acknowledgement is read after each frame. A missing one is counted in `MissedAcks`.

**Keep-alive.** The firmware returns to its logo about 2-3 s after the last frame. The original resends roughly every
150 ms (`LyLcdDevice.KeepAliveInterval`). The device does not resend on its own; the caller must keep submitting frames.

**Open questions:**

- **LY1 handshake size.** The vendor sends 512 and reads 511. Python sends 2048 and reads 512. The vendor sizes are
  used, read into a 512-byte buffer.
- **LY OUT endpoint.** The vendor uses 0x09. Python uses 0x01 but picks the first OUT pipe automatically. This code
  uses 0x09; `WinUsbTransport` falls back to the only OUT pipe if 0x09 does not exist.
- **LY padding chunks** are all zero, and real chunk headers carry the unpadded count. This follows Python; it is
  unverified.
- **LY1 write size.** The vendor writes the whole frame in one transfer. This code uses 4096-byte transfers, as the
  reference describes.
- **Acknowledgements.** Their contents are unknown and are not checked. The reference C# port waits 100 ms for one;
  this code waits `AckTimeoutMs` (default 1000).
- **Not implemented:** the streaming-firmware and short-handshake quirks (reference issue #228).

## Windows transports (`src/TCC.Usb`)

**`WinUsbTransport`** (HID type 2, F5, LY).

- Opening: `CreateFile` with the overlapped flag, then `WinUsb_Initialize`. Interface 0's pipes are enumerated.
  `PIPE_TRANSFER_TIMEOUT` is set per pipe, and `WinUsb_WritePipe` / `WinUsb_ReadPipe` run synchronously.
- Timeouts: error 121 becomes `TimeoutException` on writes and 0 bytes on reads.
- Disconnects: device-gone errors become `DeviceDisconnectedException`.
- Finding devices: `FindDevicePaths(UsbId)` finds devices bound to WinUSB. It uses the `DeviceInterfaceGUIDs`
  registry value under `HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_xxxx&PID_xxxx\<instance>\Device Parameters`, plus
  `GUID_DEVINTERFACE_USB_DEVICE` (`A5DCBF10-6530-11D2-901F-00C04FB951ED`).

**`ScsiPassThroughTransport`** (SCSI).

- Opening: open `\\.\PhysicalDriveN` or a disk interface path.
- `FindDiskPaths(UsbId)` walks the disk interfaces (`GUID_DEVINTERFACE_DISK`, `53F56307-B6BF-11D0-94F2-00A0C91EFB8B`)
  up to their USB parent.
- Access denied becomes an `IOException` that says administrator rights are required.
- Commands: each is a synchronous `DeviceIoControl` with a 4096-aligned buffer. `TimeOutValue` is in whole seconds.

Opening either transport sends nothing to the device. No test or build step opens real hardware.

## Simulated firmware

`SimulatedScsiLcdFirmware`, `SimulatedHidType2LcdFirmware`, `SimulatedF5LcdFirmware` and `SimulatedLyLcdFirmware`
implement the transport interfaces. They:

- Answer handshakes from their configured codes.
- Reassemble frames and record every deviation from the documented layout in `ProtocolErrors`.
- Expose the last frame as `SimulatedLcdFrame` (raw payload, plus RGB565 decoded to wire or logical orientation).
- Simulate unplugging (`Unplugged`), silence (`Responsive = false`), missing acknowledgements (`SendAcks = false`) and
  SCSI boot and timeout quirks.
