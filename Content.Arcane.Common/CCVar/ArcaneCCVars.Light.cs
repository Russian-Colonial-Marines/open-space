using Robust.Shared.Configuration;

namespace Content.Arcane.Common.CCVar;

[CVarDefs]
public sealed partial class ArcaneCCVars
{
    public static readonly CVarDef<bool> EnableLightsGlowing =
        CVarDef.Create("light.light.enable_lights_glowing", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> LightingShaderQuality =
        CVarDef.Create("light.shader_highlights.quality", 2, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Total samples per pixel for glow halos (64 = 32x2 rays, 32 = 16x2 rays, 16 = 8x2 rays).
    /// </summary>
    public static readonly CVarDef<int> LightingHaloSamples =
        CVarDef.Create("light.halo.samples", 64, CVar.CLIENTONLY | CVar.ARCHIVE);
}
