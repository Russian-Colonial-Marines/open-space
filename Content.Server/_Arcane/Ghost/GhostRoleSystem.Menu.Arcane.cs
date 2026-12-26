using System.Runtime.CompilerServices;
using Content.Server.Ghost.Roles.Components;
using Content.Shared.Ghost.Components;
using Content.Shared.Ghost.Roles;
using Content.Shared.Ghost.Roles.Components;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Roles.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server.Ghost.Roles;

public sealed partial class GhostRoleSystem
{
    private static readonly TimeSpan GhostRoleMenuOpenInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan GhostRoleMenuActionInterval = TimeSpan.FromMilliseconds(175);
    private static readonly ProtoId<RoleTypePrototype> AnimalRole = "Animal";
    private static readonly ProtoId<RoleTypePrototype> SiliconRole = "Silicon";
    private static readonly ProtoId<RoleTypePrototype> FreeAgentRole = "FreeAgent";
    private static readonly EntProtoId SimpleMob = "SimpleMobBase";
    private static readonly EntProtoId Animal = "BaseAnimalGhostRole";
    private static readonly EntProtoId Silicon = "MobSiliconBase";
    private readonly ConditionalWeakTable<ICommonSession, GhostRoleMenuCooldown> _ghostRoleMenuCooldowns = new();
    private readonly Dictionary<EntProtoId, GhostRoleMenuCategory> _ghostRoleMenuCategories = new();

    private bool CanUseGhostRoleMenu(ICommonSession player, out EntityUid attached)
    {
        attached = player.AttachedEntity ?? EntityUid.Invalid;
        return attached.Valid && TryComp<GhostComponent>(attached, out var ghost) && ghost.CanTakeGhostRoles;
    }

    private bool IsAvailableGhostRole(Entity<GhostRoleComponent> role)
    {
        return !TerminatingOrDeleted(role.Owner) && !MetaData(role.Owner).EntityPaused && !role.Comp.Taken;
    }

    private bool CanOpenGhostRoleMenu(ICommonSession player)
    {
        if (_openUis.ContainsKey(player) || !CanUseGhostRoleMenu(player, out _))
            return false;

        var cooldown = _ghostRoleMenuCooldowns.GetValue(player, static _ => new GhostRoleMenuCooldown());
        var now = _timing.RealTime;
        if (now < cooldown.NextOpen)
            return false;

        cooldown.NextOpen = now + GhostRoleMenuOpenInterval;
        return true;
    }

    /// <summary>
    /// Requires an eligible ghost with an open menu. Requests and follows have separate cooldowns; withdrawal is immediate.
    /// </summary>
    internal bool TryBeginGhostRoleMenuAction(ICommonSession player, MenuAction action)
    {
        if (!_openUis.ContainsKey(player) || !CanUseGhostRoleMenu(player, out _))
            return false;

        if (action == MenuAction.Withdraw)
            return true;

        var cooldown = _ghostRoleMenuCooldowns.GetValue(player, static _ => new GhostRoleMenuCooldown());
        var now = _timing.RealTime;
        ref var next = ref (action == MenuAction.Request ? ref cooldown.NextRequest : ref cooldown.NextFollow);
        if (now < next)
            return false;

        next = now + GhostRoleMenuActionInterval;
        return true;
    }

    private void OnGhostRoleMenuPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>())
            _ghostRoleMenuCategories.Clear();
    }

    private (GhostRoleMenuCategory Category, EntProtoId? Icon) GetGhostRoleMenuInfo(
        EntityUid uid,
        GhostRoleComponent role,
        List<ProtoId<AntagPrototype>> antags)
    {
        EntProtoId? icon = null;
        if (MetaData(uid).EntityPrototype is { } prototype)
            icon = new EntProtoId(prototype.ID);

        if (TryComp<GhostRoleMobSpawnerComponent>(uid, out var spawner) && spawner.Prototype is { } spawned)
            icon = spawned;

        var category = GhostRoleMenuCategory.Other;
        if (icon is { } target && !_ghostRoleMenuCategories.TryGetValue(target, out category))
        {
            foreach (var (id, _) in ProtoMan.EnumerateAllParents<EntityPrototype>(target.Id, includeSelf: true))
            {
                if (id == Silicon.Id)
                {
                    category = GhostRoleMenuCategory.Silicon;
                    break;
                }

                if (id == SimpleMob.Id || id == Animal.Id)
                    category = GhostRoleMenuCategory.Animals;
            }

            _ghostRoleMenuCategories[target] = category;
        }

        // The entity's shape does not override the behavior described by its mind role.
        var independent = false;
        var hostile = false;
        foreach (var id in role.MindRoles)
        {
            if (!ProtoMan.TryIndex(id, out var mind) || !mind.TryComp<MindRoleComponent>(out var comp, Factory))
                continue;

            independent |= comp.RoleType == FreeAgentRole;
            hostile |= comp.Antag && comp.RoleType != FreeAgentRole;
            if (comp.RoleType == AnimalRole)
                category = GhostRoleMenuCategory.Animals;
            else if (comp.RoleType == SiliconRole)
                category = GhostRoleMenuCategory.Silicon;
        }

        if (hostile || antags.Count > 0 && !independent)
            category = GhostRoleMenuCategory.Antagonists;
        else if (independent)
            category = GhostRoleMenuCategory.Independent;
        else if (category == GhostRoleMenuCategory.Other && role.JobProto != null)
            category = GhostRoleMenuCategory.Station;

        return (category, role.MenuIconPrototype ?? icon);
    }

    internal enum MenuAction : byte
    {
        Request,
        Follow,
        Withdraw,
    }

    private sealed class GhostRoleMenuCooldown
    {
        public TimeSpan NextOpen;
        public TimeSpan NextRequest;
        public TimeSpan NextFollow;
    }
}
