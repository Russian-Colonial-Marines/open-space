using Content.Arcane.Common.DiscordRoles;
using Robust.Shared.Player;

namespace Content.Arcane.Shared.DiscordRoles;

public interface ISharedDiscordRoleManager : IJobPlaytimeUnlock
{
    bool IJobPlaytimeUnlock.HasJobPlaytimeUnlock(ICommonSession session) =>
        HasRole(session, DiscordRole.UnlockRoles) ||
        HasRole(session, DiscordRole.SponsorTier2) ||
        HasRole(session, DiscordRole.AdminBenefit);

    bool HasRole(ICommonSession session, DiscordRole role);

    bool HasAnyRole(ICommonSession session, HashSet<DiscordRole> roles);
}
