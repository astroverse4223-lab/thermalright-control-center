using System.Text.Json.Serialization;
using SkiaSharp;
using TCC.Core.Color;

namespace TCC.Display;

[JsonConverter(typeof(JsonStringEnumConverter<FitMode>))]
public enum FitMode
{
    /// <summary>Scale to cover the panel, cropping the overflow.</summary>
    Fill,
    /// <summary>Scale to fit inside the panel, letterboxing with the background color.</summary>
    Fit,
    /// <summary>Stretch to the panel, ignoring aspect ratio.</summary>
    Stretch,
    /// <summary>No scaling; centered.</summary>
    Center,
}

/// <summary>How content is placed on an LCD panel.</summary>
public sealed class DisplayOptions
{
    /// <summary>Clockwise rotation applied when sending to the panel: 0, 90, 180 or 270.</summary>
    public int Rotation { get; set; }
    public FitMode Fit { get; set; } = FitMode.Fill;
    public Rgb Background { get; set; } = Rgb.Black;
    /// <summary>Additional zoom on top of the fit mode (1 = none).</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>Pan, -1..1 of the overflow on each axis.</summary>
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    /// <summary>Host-side dimming, 0-100 (applied to pixels; panels expose no verified brightness command).</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>Frames per second sent to the panel.</summary>
    public int FrameRate { get; set; } = 20;

    public DisplayOptions Clone() => (DisplayOptions)MemberwiseClone();

    public void Normalize()
    {
        Rotation = ((Rotation % 360) + 360) % 360 / 90 * 90;
        Zoom = Math.Clamp(Zoom is double.NaN ? 1 : Zoom, 0.1, 10);
        OffsetX = Math.Clamp(OffsetX, -1, 1);
        OffsetY = Math.Clamp(OffsetY, -1, 1);
        Brightness = Math.Clamp(Brightness, 5, 100);
        FrameRate = Math.Clamp(FrameRate, 1, 60);
    }
}

public static class SkColorExtensions
{
    public static SKColor ToSk(this Rgb c, byte alpha = 255) => new(c.R, c.G, c.B, alpha);
}
