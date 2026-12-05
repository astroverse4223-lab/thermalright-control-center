namespace TCC.Protocols.Lcd;

/// <summary>How a panel's firmware expects frame pixels.</summary>
public enum LcdPixelEncoding
{
    Rgb565LittleEndian,
    Rgb565BigEndian,
    Jpeg,
}

/// <summary>
/// Geometry and encoding of one LCD panel, derived from its handshake reply.
/// </summary>
/// <param name="Width">Logical canvas width: frames passed to <see cref="TCC.Core.Devices.ILcdDevice.SubmitFrame"/> must have this width.</param>
/// <param name="Height">Logical canvas height.</param>
/// <param name="Encoding">Wire pixel encoding.</param>
/// <param name="WireRotation">
/// Clockwise rotation (0/90/180/270) the original software applies to the logical canvas before encoding, at user
/// orientation 0 (the "encode base" of the documented rotation tables). For 90/270 the wire image is Height×Width.
/// </param>
/// <param name="Fbl">Resolution code ("FBL") the panel resolved to.</param>
/// <param name="Pm">Product-mode byte (equals the FBL / identity byte on SCSI and F5 panels).</param>
/// <param name="Sub">SUB byte (0 when the protocol has none).</param>
public sealed record LcdPanelProfile(int Width, int Height, LcdPixelEncoding Encoding, int WireRotation, int Fbl, int Pm, int Sub)
{
    public bool IsJpeg => Encoding == LcdPixelEncoding.Jpeg;

    public Rgb565ByteOrder ByteOrder => Encoding == LcdPixelEncoding.Rgb565BigEndian ? Rgb565ByteOrder.BigEndian : Rgb565ByteOrder.LittleEndian;

    /// <summary>Width of the image as sent on the wire (after <see cref="WireRotation"/>).</summary>
    public int WireWidth => WireRotation is 90 or 270 ? Height : Width;

    /// <summary>Height of the image as sent on the wire (after <see cref="WireRotation"/>).</summary>
    public int WireHeight => WireRotation is 90 or 270 ? Width : Height;

    /// <summary>Bytes of one RGB565 frame at this resolution.</summary>
    public int Rgb565FrameBytes => Rgb565.FrameLength(Width, Height);

    /// <summary>Stable model code for logs and settings, e.g. "FBL100-PM100-SUB0".</summary>
    public string ModelCode => $"FBL{Fbl}-PM{Pm}-SUB{Sub}";

    public string Describe()
    {
        var encoding = Encoding switch
        {
            LcdPixelEncoding.Jpeg => "JPEG",
            LcdPixelEncoding.Rgb565BigEndian => "RGB565 big-endian",
            _ => "RGB565 little-endian",
        };
        return $"{Width}x{Height} {encoding} (FBL {Fbl}, PM {Pm}, SUB {Sub}, wire rotation {WireRotation}°)";
    }
}
