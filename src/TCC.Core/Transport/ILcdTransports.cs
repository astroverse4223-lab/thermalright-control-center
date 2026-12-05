namespace TCC.Core.Transport;

/// <summary>
/// A raw USB bulk channel to one LCD device interface. Implementations: the WinUSB transport (real hardware) and
/// simulated firmware (tests / simulator mode). Not thread-safe: callers must serialize access, which
/// <see cref="Devices.DeviceCommandQueue"/> does.
/// </summary>
public interface IBulkTransport : IDisposable
{
    bool IsOpen { get; }

    /// <summary>True when this transport talks to simulated firmware rather than hardware.</summary>
    bool IsSimulated { get; }

    /// <summary>
    /// Writes the whole buffer to an OUT endpoint (address without the 0x80 direction bit, e.g. 0x02) as one bulk
    /// transfer. An empty buffer sends a zero-length packet. Returns only after every byte was accepted.
    /// </summary>
    /// <exception cref="TimeoutException">The transfer did not complete in time (it has been cancelled).</exception>
    /// <exception cref="DeviceDisconnectedException">The device was removed.</exception>
    /// <exception cref="IOException">Any other transfer failure, including a short write.</exception>
    void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs);

    /// <summary>
    /// Reads one bulk transfer from an IN endpoint (address with the 0x80 direction bit, e.g. 0x81).
    /// Returns the byte count, or 0 on timeout.
    /// </summary>
    /// <exception cref="DeviceDisconnectedException">The device was removed.</exception>
    /// <exception cref="IOException">Any other transfer failure.</exception>
    int Read(byte endpoint, Span<byte> buffer, int timeoutMs);
}

/// <summary>How one SCSI command ended.</summary>
public enum ScsiCommandOutcome
{
    /// <summary>The command completed and the device reported SCSI status GOOD.</summary>
    Success,
    /// <summary>The command reached the device, which answered with a non-GOOD SCSI status (see the sense data).</summary>
    DeviceError,
    /// <summary>
    /// The OS reported a timeout. Data-in bytes may still have been delivered: some panels answer their poll this way
    /// (documented as ERROR_SEM_TIMEOUT with status GOOD on Windows), so callers decide whether the data is usable.
    /// </summary>
    TimedOut,
    /// <summary>The OS failed the request for another reason (see <see cref="ScsiCommandResult.OsError"/>).</summary>
    TransportError,
}

/// <summary>Result of one SCSI pass-through command.</summary>
public readonly record struct ScsiCommandResult(
    ScsiCommandOutcome Outcome,
    byte ScsiStatus,
    int DataTransferred,
    int OsError,
    byte[]? Sense = null)
{
    public bool Succeeded => Outcome == ScsiCommandOutcome.Success;

    public static ScsiCommandResult Ok(int transferred) => new(ScsiCommandOutcome.Success, 0, transferred, 0);

    public override string ToString() => Outcome switch
    {
        ScsiCommandOutcome.Success => $"success ({DataTransferred} bytes)",
        ScsiCommandOutcome.DeviceError => $"SCSI status 0x{ScsiStatus:X2}" +
            (Sense is { Length: > 0 } ? $", sense {Convert.ToHexString(Sense, 0, Math.Min(Sense.Length, 18))}" : ""),
        ScsiCommandOutcome.TimedOut => $"timed out (OS error {OsError}, SCSI status 0x{ScsiStatus:X2})",
        _ => $"transport error (OS error {OsError})",
    };
}

/// <summary>
/// A SCSI command channel to one USB mass-storage LCD (SCSI pass-through on real hardware, simulated firmware in tests).
/// Not thread-safe: callers must serialize access, which <see cref="Devices.DeviceCommandQueue"/> does.
/// A device that disappears raises <see cref="DeviceDisconnectedException"/>; every other failure is reported through
/// <see cref="ScsiCommandResult"/> so protocol code can apply its own policy.
/// </summary>
public interface IScsiTransport : IDisposable
{
    bool IsOpen { get; }

    /// <summary>True when this transport talks to simulated firmware rather than hardware.</summary>
    bool IsSimulated { get; }

    /// <summary>Executes a CDB with a data-out phase (no data phase when <paramref name="data"/> is empty).</summary>
    /// <exception cref="DeviceDisconnectedException">The device was removed.</exception>
    ScsiCommandResult ExecuteOut(ReadOnlySpan<byte> cdb, ReadOnlySpan<byte> data, int timeoutMs);

    /// <summary>
    /// Executes a CDB with a data-in phase into <paramref name="data"/>. The buffer is zero-filled before the command,
    /// so bytes the device did not deliver read as zero.
    /// </summary>
    /// <exception cref="DeviceDisconnectedException">The device was removed.</exception>
    ScsiCommandResult ExecuteIn(ReadOnlySpan<byte> cdb, Span<byte> data, int timeoutMs);
}
