using Robust.Shared.Configuration;

namespace Content.Arcane.Common.CCVar;

public sealed partial class ArcaneCVars
{
    public static readonly CVarDef<string> EnvThemePolicy =
        CVarDef.Create("arcane.env_theme.policy", "force", CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EnvThemeDefaultEnvironment =
        CVarDef.Create("arcane.env_theme.default_environment", "NewArcane", CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<bool> EnvThemeVoteEnabled =
        CVarDef.Create("arcane.env_theme.vote_enabled", true, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    /// Seconds after round cleanup before the automatic lobby vote.
    /// </summary>
    public static readonly CVarDef<float> EnvThemeVoteDelay =
        CVarDef.Create("arcane.env_theme.vote_delay", 25f, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    /// Duration in seconds of each environment or airlock vote stage.
    /// </summary>
    public static readonly CVarDef<int> EnvThemeVoteDuration =
        CVarDef.Create("arcane.env_theme.vote_duration", 30, CVar.SERVERONLY | CVar.ARCHIVE);

    /// <summary>
    /// Maximum successful countdown extension in seconds per lobby.
    /// </summary>
    public static readonly CVarDef<int> EnvThemeMaxLobbyDelay =
        CVarDef.Create("arcane.env_theme.max_lobby_delay", 60, CVar.SERVERONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EnvThemeClientEnvironment =
        CVarDef.Create("arcane.env_theme.client_environment", "ServerVote", CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EnvThemeClientAirlock =
        CVarDef.Create("arcane.env_theme.client_airlock", "Default", CVar.CLIENTONLY | CVar.ARCHIVE);
}
