using Robust.Shared.Player;

namespace Content.Arcane.Common.DiscordRoles;

/// <summary>
/// Optional source of the playtime exemption for station jobs. Other requirements still apply.
/// </summary>
public interface IJobPlaytimeUnlock
{
    /// <summary>
    /// Raised when cached roles change, so the client can refresh job availability.
    /// </summary>
    event Action? RolesUpdated;

    /// <summary>
    /// Checks the current entitlement for this session. This does not decide which jobs honor it.
    /// </summary>
    bool HasJobPlaytimeUnlock(ICommonSession session);
}
