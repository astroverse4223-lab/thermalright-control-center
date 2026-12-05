using TCC.Core.Transport;

namespace TCC.Protocols.Lcd;

/// <summary>
/// Presents an HID report channel as an <see cref="IBulkTransport"/>, for LCDs that enumerate as HID class instead of
/// being bound to WinUSB. Writes are split into <see cref="IHidTransport.ReportSize"/>-byte output reports (the last one
/// zero-padded); reads return one input report. Endpoint numbers are ignored because HID has one pipe per direction.
/// <para>
/// The reference documents the original TRCC sending HID type 2 (0416:5302) frames this way as consecutive 512-byte
/// reports. Whether F5 or LY panels can be driven through HID is undocumented.
/// </para>
/// </summary>
public sealed class HidReportBulkAdapter(IHidTransport hid) : IBulkTransport
{
    public IHidTransport Inner { get; } = hid;
    public bool IsOpen => Inner.IsOpen;
    public bool IsSimulated => Inner.IsSimulated;

    public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
    {
        var size = Inner.ReportSize;
        if (size <= 0) throw new IOException("The HID device reports no usable report size.");
        if (data.IsEmpty) return; // HID has no zero-length packets; the protocols that use this adapter never send one.
        var report = new byte[size];
        for (var offset = 0; offset < data.Length; offset += size)
        {
            var count = Math.Min(size, data.Length - offset);
            data.Slice(offset, count).CopyTo(report);
            report.AsSpan(count).Clear();
            Inner.Write(report, timeoutMs);
        }
    }

    public int Read(byte endpoint, Span<byte> buffer, int timeoutMs) => Inner.Read(buffer, timeoutMs);

    public void Dispose() => Inner.Dispose();
}
