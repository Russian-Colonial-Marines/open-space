using Robust.Shared.Configuration;

namespace Content.OpenSpace.Shared.ImageVisuals;

/// <summary>
/// Server policy may lower these client safety ceilings. Network uploads also have their own netres limit.
/// </summary>
[CVarDefs]
public sealed partial class ImageVisualsCVars
{
    public const int FileCeiling = 5 * 1024 * 1024;
    public const int DimensionCeiling = 4096;
    public const int PixelCeiling = DimensionCeiling * DimensionCeiling;
    private const CVar Flags = CVar.SERVER | CVar.REPLICATED;

    public static readonly CVarDef<int> MaxFileBytes =
        CVarDef.Create("image_visuals.max_file_bytes", FileCeiling, Flags);

    public static readonly CVarDef<int> MaxWidth =
        CVarDef.Create("image_visuals.max_width", DimensionCeiling, Flags);

    public static readonly CVarDef<int> MaxHeight =
        CVarDef.Create("image_visuals.max_height", DimensionCeiling, Flags);

    public static readonly CVarDef<int> MaxPixels =
        CVarDef.Create("image_visuals.max_pixels", PixelCeiling, Flags);

    public static readonly CVarDef<int> MaxDecodedBytes =
        CVarDef.Create("image_visuals.max_decoded_bytes", PixelCeiling * 4, Flags);
}
