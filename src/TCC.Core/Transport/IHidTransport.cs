namespace TCC.Core.Transport;

/// <summary>
/// A raw HID report channel to one physical device. Implementations: the Win32 HID transport (real hardware)
/// and simulated firmware (tests / simulator mode). Not thread-safe: callers must serialize access, which
/// <see cref="Devices.DeviceCommandQueue"/> does.
/// </summary>
public interface IHidTransport : IDisposable
{
    /// <summary>Report payload size excluding the report-id byte (e.g. 64).</summary>
    int ReportSize { get; }

    bool IsOpen { get; }

    /// <summary>True when this transport talks to simulated firmware rather than hardware.</summary>
    bool IsSimulated { get; }

    /// <summary>Writes one output report. <paramref name="report"/> excludes the report-id byte and must be <see cref="ReportSize"/> long.</summary>
    /// <exception cref="TimeoutException">The write did not complete in time.</exception>
    /// <exception cref="DeviceDisconnectedException">The device was removed.</exception>
    void Write(ReadOnlySpan<byte> report, int timeoutMs);

    /// <summary>Reads one input report (without the report-id byte). Returns the byte count, or 0 on timeout.</summary>
    int Read(Span<byte> buffer, int timeoutMs);

    /// <summary>Discards queued input reports held by the OS.</summary>
    void FlushInput();
}

/// <summary>A device disappeared mid-operation.</summary>
public sealed class DeviceDisconnectedException(string message, Exception? inner = null) : IOException(message, inner);
