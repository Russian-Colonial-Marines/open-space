using Robust.Shared.Configuration;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// Configuration variables governing the Arcane PDA messenger.
/// </summary>
[CVarDefs]
public sealed partial class ArcanePdaMessengerCVars
{
    /// <summary>
    /// Whether PDA messaging is enabled server-wide.
    /// </summary>
    public static readonly CVarDef<bool> Enabled =
        CVarDef.Create("pda_messenger.enabled", true, CVar.SERVERONLY);

    /// <summary>
    /// Maximum character length of a single PDA message.
    /// </summary>
    public static readonly CVarDef<int> MaxMessageLength =
        CVarDef.Create("pda_messenger.max_message_length", 100, CVar.SERVER | CVar.REPLICATED);

    /// <summary>
    /// Maximum number of messages kept per conversation on the server and on each PDA.
    /// </summary>
    public static readonly CVarDef<int> HistoryCap =
        CVarDef.Create("pda_messenger.history_cap", 100, CVar.SERVER | CVar.REPLICATED);
}
