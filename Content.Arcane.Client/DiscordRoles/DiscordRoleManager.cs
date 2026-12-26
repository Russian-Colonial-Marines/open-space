using Content.Arcane.Shared.DiscordRoles;
using Robust.Client.Player;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Arcane.Client.DiscordRoles;

public sealed partial class DiscordRoleManager : IPostInjectInit, ISharedDiscordRoleManager
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IPlayerManager _player = default!;

    private readonly HashSet<DiscordRole> _roles = [];

    public event Action? RolesUpdated;
    public bool RolesLoaded { get; private set; }

    public bool HasRole(ICommonSession session, DiscordRole role)
    {
        return _player.LocalSession?.UserId == session.UserId && _roles.Grants(role);
    }

    public bool HasAnyRole(ICommonSession session, HashSet<DiscordRole> roles)
    {
        if (_player.LocalSession?.UserId != session.UserId)
            return false;

        foreach (var role in roles)
        {
            if (_roles.Grants(role))
                return true;
        }

        return false;
    }

    private void OnStatus(DiscordRolesStatusMsg message)
    {
        _roles.Clear();
        _roles.UnionWith(message.Roles);
        RolesLoaded = true;
        RolesUpdated?.Invoke();
    }

    private void OnDisconnected(object? sender, NetDisconnectedArgs args)
    {
        _roles.Clear();
        RolesLoaded = false;
        RolesUpdated?.Invoke();
    }

    void IPostInjectInit.PostInject()
    {
        _net.RegisterNetMessage<DiscordRolesStatusMsg>(OnStatus);
        _net.Disconnect += OnDisconnected;
    }
}
