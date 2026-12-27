using Content.OpenSpace.Shared.ImageVisuals;
using Robust.Shared.Configuration;

namespace Content.OpenSpace.Client.ImageVisuals;

/// <summary>
/// A snapshot of policy for one open. A malformed server setting cannot relax the local ceilings.
/// </summary>
public readonly record struct ImageVisualsLimits(int FileBytes, int Width, int Height, int Pixels, int DecodedBytes)
{
    internal static ImageVisualsLimits Read(IConfigurationManager config)
    {
        return new ImageVisualsLimits(
            Math.Clamp(config.GetCVar(ImageVisualsCVars.MaxFileBytes), 0, ImageVisualsCVars.FileCeiling),
            Math.Clamp(config.GetCVar(ImageVisualsCVars.MaxWidth), 0, ImageVisualsCVars.DimensionCeiling),
            Math.Clamp(config.GetCVar(ImageVisualsCVars.MaxHeight), 0, ImageVisualsCVars.DimensionCeiling),
            Math.Clamp(config.GetCVar(ImageVisualsCVars.MaxPixels), 0, ImageVisualsCVars.PixelCeiling),
            Math.Clamp(config.GetCVar(ImageVisualsCVars.MaxDecodedBytes), 0, ImageVisualsCVars.PixelCeiling * 4));
    }

    internal bool Allows(Vector2i size)
    {
        var pixels = (long) size.X * size.Y;
        return size.X > 0 && size.Y > 0 && size.X <= Width && size.Y <= Height &&
               pixels <= Pixels && pixels * 4 <= DecodedBytes;
    }
}
