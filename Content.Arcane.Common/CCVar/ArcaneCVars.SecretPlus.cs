using Robust.Shared.Configuration;

namespace Content.Arcane.Common.CCVar;

public sealed partial class ArcaneCVars
{
    /// <summary>
    /// Base delay in seconds before Secret+ first tries to schedule a station event.
    /// </summary>
    public static readonly CVarDef<float> SecretPlusFirstEventDelay =
        CVarDef.Create("gamedirector.minimumtimeuntilfirstevent", 300f, CVar.SERVERONLY);

    /// <summary>
    /// Scales the initial chaos budget for Secret+ round-start antagonists.
    /// </summary>
    public static readonly CVarDef<float> SecretPlusRoundstartChaosMultiplier =
        CVarDef.Create("gamedirector.roundstart_chaos_score_multiplier", 1f, CVar.SERVERONLY);
}
