# Architecture

C#/.NET 10, WinUI 3 (Windows App SDK 2.7, unpackaged, self-contained). Pure logic targets `net10.0` and Windows integration targets `net10.0-windows10.0.26100.0`; both TFMs are defined once in `Directory.Build.props`.

## Projects

```
src/
  TCC.Core               Device abstractions, USB ids, known-device catalog, colour, serialized command queue,
                         sensor model (HardwareSnapshot, MetricCatalog, MetricHistory), ProductInfo.
  TCC.Usb                Win32 transports: HID (overlapped I/O with hard timeouts), WinUSB, SCSI pass-through.
  TCC.DeviceDiscovery    Passive scanner (PnP tree, HID caps, cached descriptors), DeviceManager (hot-plug,
                         reconnection, sleep/resume, simulator), hardware report.
  TCC.Protocols          LED HID protocol + model registry; LCD families (SCSI, HID type 2, F5, LY);
                         simulated firmware for every family.
  TCC.Lighting           Effect engine and segment layouts (seven-segment digits, indicators, borders) per LED style.
  TCC.HardwareMonitoring LibreHardwareMonitor + Windows counter sources, availability notes, history.
  TCC.Display            Frame composition (rotation, fit, zoom, brightness), image/GIF/video sources (Skia,
                         Media Foundation), DisplayController render loop, JPEG encoder for JPEG panels.
  TCC.LcdStudio          Theme document model (polymorphic widgets), theme renderer, starter themes,
                         theme library with validated .tcctheme import/export.
  TCC.FanControl         Curves, curve engine (hysteresis, ramp, emergency, pump floor), controller with
                         layered write gating and BIOS restore, LibreHardwareMonitor backend.
  TCC.Profiles           AppSettings, profiles, automation rules and evaluator, profile store.
  TCC.Diagnostics        Redaction and support-bundle builder.
  TCC.Infrastructure     Paths (installed/portable), atomic JSON store, Serilog logging, elevation,
                         start-up registration, single instance, power events.
  TCC.Runtime            Composition root (AppCore) and services: settings, LED, LCD, fans, profiles, diagnostics.
  TCC.App                WinUI 3 shell: 10 pages, tray icon, window management.
  TCC.DiagTool           tcc-diag command-line tool.
tests/
  TCC.Core.Tests, TCC.Protocols.Tests, TCC.Device.Tests, TCC.Integration.Tests
installers/              WiX 5 MSI project and the release build script.
```

The UI depends only on `TCC.Runtime`. Nothing below `TCC.Runtime` references WinUI, so the full back end can run headless, as the integration tests and `tcc-diag` do.

## Device pipeline

```
DeviceScanner (passive) ──► DeviceManager ──► IDeviceFactory ──► IThermalrightDevice
                                │                                   │  (HidLedDevice / *LcdDevice)
                                │                                   ▼
                                │                           DeviceCommandQueue (one worker thread per device:
                                │                           commands in order, frames coalesced, min gap)
                                │                                   ▼
                                │                           IHidTransport / IBulkTransport / IScsiTransport
                                ▼
                     LedService / LcdService sessions ◄── settings, profiles, sensors
```

- **Identification before commands.** A device gets its handshake only when the USB ID, the interface layout (HID usage page and report sizes, or WinUSB/SCSI binding) and the driver all match a known family with high confidence. Unknown devices are never written to.
- **One queue per device.** Commands run strictly in order. A newer frame supersedes one still waiting (counted as *dropped*), so a slow device never builds latency. Every transfer has a hard timeout. A failed device is closed and retried with back-off.
- **LED handshake cache.** The `0416:8001` controller may answer identification only once per power cycle, so the result is cached per USB location and reused on reconnect (`ILedProbeCache`).
- **Simulation.** Simulated devices use the same device classes with an in-memory firmware behind the transport interface. They are tagged `IsSimulated` and labelled everywhere in the UI. Real and simulated devices never share keys.

## Rendering

- **LED:** `EffectEngine.Render(layout, settings, input, t, page)` produces a full per-LED colour frame every 50 ms (20 fps). Unchanged frames are not resent, apart from a 1 s keep-alive. Digit segments come from the layout's seven-segment renderer, and the frame goes to the queue as one packet.
- **LCD:** `DisplayController` renders `IDisplayContent` (a theme or media) on a logical canvas. `FrameComposer.ToNative` rotates and applies brightness for the panel's native orientation, and the device class encodes RGB565 or JPEG. It renders only when content changed, a refresh interval is due, or a keep-alive is needed.

## Safety mechanisms

| Concern | Mechanism |
|---|---|
| Unknown or undocumented device | Passive detection only; no commands unless identified (`KnownDevices`, `DeviceManager` factories). |
| LCD protocols unverified on hardware | Behind *Experimental LCD support* (off by default). |
| Fan writes | Global opt-in, per-channel opt-in, write-and-read-back verification, elevation required; GPU fans never written. |
| Fan restore | On stop, exit, crash (unhandled-exception and process-exit hooks), suspend, sensor loss; a marker file detects a hard kill and restores on next start. |
| Crash recovery | `session.lock` marker, crash report written to `%LOCALAPPDATA%\…\crash`, Home notice on next start. |
| Settings integrity | Atomic write (temp file + replace) with `.bak`; schema version and `Normalize()` clamp bad values. |
| Theme/profile import | Size, entry-count, extension and path-traversal validation before extraction. |
| Diagnostics privacy | `Redaction` removes the user name, machine name, profile paths and email addresses; serials are removed unless the user opts in. |

## Threading

The UI thread only reads service state and posts commands. Device I/O runs on per-device worker threads, sensor sampling and rendering on background loops. Services raise events, and pages marshal them with `DispatcherQueue.TryEnqueue`. Pages poll with a `DispatcherTimer` only while they are visible.
