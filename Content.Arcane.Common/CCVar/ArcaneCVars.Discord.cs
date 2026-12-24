using Robust.Shared.Configuration;

namespace Content.Arcane.Common.CCVar;

public sealed partial class ArcaneCVars
{
    /// <summary>
    /// Discord webhook that gets a message for every server and role ban. Empty disables it.
    /// </summary>
    public static readonly CVarDef<string> DiscordBanWebhook =
        CVarDef.Create("discord.ban_webhook", string.Empty, CVar.SERVERONLY | CVar.CONFIDENTIAL);

    /// <summary>
    /// Requires a linked Discord account before allowing a player to connect.
    /// </summary>
    public static readonly CVarDef<bool> RMCDiscordAccountLinkRequired =
        CVarDef.Create("rmc.discord_account_link_required", true, CVar.SERVERONLY);

    /// <summary>
    /// Allows database admins to bypass <c>rmc.discord_account_link_required</c>.
    /// </summary>
    public static readonly CVarDef<bool> DiscordRequireLinkAdminBypass =
        CVarDef.Create("discord.require_link_admin_bypass", true, CVar.SERVERONLY);

    /// <summary>
    /// Allows manually whitelisted players to bypass <c>rmc.discord_account_link_required</c>.
    /// </summary>
    public static readonly CVarDef<bool> DiscordRequireLinkWhitelistBypass =
        CVarDef.Create("discord.require_link_whitelist_bypass", false, CVar.SERVERONLY);
}
