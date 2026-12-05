using TCC.Core.Devices;
using TCC.Core.Transport;
using TCC.Protocols.Led;

namespace TCC.Protocols.Tests;

/// <summary>Helpers for the LED tests. Nothing here touches hardware.</summary>
internal static class LedTestSupport
{
    public static DeviceIdentity Identity(string key = "sim-led") =>
        new(key, new UsbId(0x0416, 0x8001), DeviceFamily.HidLed, "Simulated LED controller", null, null, "test", true);

    public static readonly HidLedDeviceOptions OneAttempt = new() { HandshakeAttempts = 1, HandshakeReadTimeoutMs = 200 };

    public static byte[] Reply(byte[] header, byte sub, byte pm)
    {
        var r = new byte[LedProtocol.ReportSize];
        header.CopyTo(r, 0);
        r[4] = sub;
        r[5] = pm;
        r[12] = LedProtocol.CommandInit;
        return r;
    }

    public static byte[] MagicReply(byte pm, byte sub = 0) => Reply([0xDA, 0xDB, 0xDC, 0xDD], sub, pm);
}

/// <summary>
/// A HID transport whose handshake answers are scripted: each handshake write queues the next scripted batch of input
/// reports. Optionally throws on writes/reads. Records every report written.
/// </summary>
internal sealed class ScriptedHidTransport : IHidTransport
{
    private readonly Queue<byte[][]> _batches;
    private readonly Queue<byte[]> _input = new();

    public ScriptedHidTransport(params byte[][][] batches) => _batches = new Queue<byte[][]>(batches);

    public List<byte[]> Written { get; } = [];
    public int ReportSize => LedProtocol.ReportSize;
    public bool IsOpen { get; private set; } = true;
    public bool IsSimulated => true;
    public Exception? ThrowOnWrite { get; set; }
    public Exception? ThrowOnRead { get; set; }

    /// <summary>When set, every read returns this report (an endlessly chatty device).</summary>
    public byte[]? EndlessReply { get; set; }

    public int HandshakesWritten => Written.Count(r => r[12] == LedProtocol.CommandInit);

    public void Write(ReadOnlySpan<byte> report, int timeoutMs)
    {
        if (ThrowOnWrite is { } ex) throw ex;
        Written.Add(report.ToArray());
        if (report[12] == LedProtocol.CommandInit && _batches.Count > 0)
            foreach (var r in _batches.Dequeue()) _input.Enqueue(r);
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        if (ThrowOnRead is { } ex) throw ex;
        var r = EndlessReply ?? (_input.Count > 0 ? _input.Dequeue() : null);
        if (r is null) return 0;
        var n = Math.Min(r.Length, buffer.Length);
        r.AsSpan(0, n).CopyTo(buffer);
        return n;
    }

    public void FlushInput() => _input.Clear();

    public void Dispose() => IsOpen = false;
}
