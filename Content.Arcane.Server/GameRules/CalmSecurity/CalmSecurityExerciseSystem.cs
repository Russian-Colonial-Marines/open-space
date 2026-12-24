using Content.Server.StationEvents.Components;
using Content.Server.StationEvents.Events;
using Content.Shared.Chat;
using Content.Shared.GameTicking.Components;
using Robust.Shared.Player;

namespace Content.Arcane.Server.GameRules.CalmSecurity;

/// <summary>
/// Spawns the training case on the station before announcing the security exercise.
/// </summary>
public sealed partial class CalmSecurityExerciseSystem : StationEventSystem<CalmSecurityExerciseComponent>
{
    protected override void Added(Entity<CalmSecurityExerciseComponent, GameRuleComponent> ent, ref GameRuleAddedEvent args)
    {
        if (!Station.TryFindRandomTile(out _, out _, out _, out var coordinates))
        {
            // Prevent the station scheduler from starting a rule with no case location.
            RemComp<StationEventComponent>(ent);
            QueueDel(ent);
            return;
        }

        ent.Comp1.CaseLocation = coordinates;
        base.Added(ent, ref args);
    }

    protected override void Started(Entity<CalmSecurityExerciseComponent, GameRuleComponent> ent, ref GameRuleStartedEvent args)
    {
        base.Started(ent, ref args);
        if (ent.Comp1.CaseLocation is not { } location || TerminatingOrDeleted(location.EntityId))
        {
            if (!Station.TryFindRandomTile(out _, out _, out _, out location))
            {
                Log.Warning("Could not place the security exercise case after its initial grid was removed.");
                return;
            }
        }

        Spawn(ent.Comp1.CasePrototype, location);
        var recipients = Filter.Empty().AddWhere(GameTicker.UserHasJoinedGame);
        ChatSystem.DispatchFilteredAnnouncement(null, AnnouncementKind.Event, recipients,
            Loc.GetString(ent.Comp1.Announcement), playSound: false);
    }
}
