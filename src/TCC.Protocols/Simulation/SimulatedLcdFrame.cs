using TCC.Protocols.Lcd;

namespace TCC.Protocols.Simulation;

/// <summary>One complete frame as received by simulated LCD firmware, with helpers to decode it for tests and previews.</summary>
public sealed class SimulatedLcdFrame
{
    public SimulatedLcdFrame(byte[] payload, LcdPanelProfile profile)
    {
        Payload = payload;
        Profile = profile;
        if (profile.IsJpeg && JpegInfo.TryReadDimensions(payload, out var w, out var h))
            (WireWidth, WireHeight) = (w, h);
        else
            (WireWidth, WireHeight) = (profile.WireWidth, profile.WireHeight);
    }

    /// <summary>The payload exactly as it arrived (RGB565 or JPEG bytes, without protocol framing).</summary>
    public byte[] Payload { get; }

    /// <summary>The panel profile the firmware simulates.</summary>
    public LcdPanelProfile Profile { get; }

    public bool IsJpeg => Profile.IsJpeg;

    /// <summary>Image size as stored on the wire (after the panel's wire rotation; read from the SOF for JPEG).</summary>
    public int WireWidth { get; }
    public int WireHeight { get; }

    /// <summary>Decodes an RGB565 payload to BGRA32 in wire orientation; null for JPEG frames.</summary>
    public byte[]? DecodeWireBgra()
    {
        if (IsJpeg) return null;
        var bgra = new byte[WireWidth * WireHeight * 4];
        Rgb565.ToBgra32(Payload, WireWidth, WireHeight, bgra, Profile.ByteOrder);
        return bgra;
    }

    /// <summary>
    /// Decodes an RGB565 payload and undoes the panel's wire rotation, giving the logical
    /// <see cref="LcdPanelProfile.Width"/>×<see cref="LcdPanelProfile.Height"/> canvas (for previews); null for JPEG.
    /// </summary>
    public byte[]? DecodeLogicalBgra()
    {
        if (IsJpeg) return null;
        var bgra = new byte[WireWidth * WireHeight * 4];
        Rgb565.ToBgra32(Payload, WireWidth, WireHeight, bgra, Profile.ByteOrder, (360 - Profile.WireRotation) % 360);
        return bgra;
    }
}
