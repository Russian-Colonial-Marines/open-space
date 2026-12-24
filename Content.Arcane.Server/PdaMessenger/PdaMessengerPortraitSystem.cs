using Content.Shared.Access.Systems;
using Content.Shared.Chat;
using Content.Shared.GameTicking;
using Content.Shared.Roles;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Captures public appearance and assigned job on the original ID card, without inspecting worn equipment.
/// </summary>
public sealed partial class PdaMessengerPortraitSystem : EntitySystem
{
    [Dependency] private SharedIdCardSystem _cards = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawn);
    }

    private void OnPlayerSpawn(PlayerSpawnCompleteEvent ev)
    {
        if (ev.JobId is not { } jobId || !_prototypes.TryIndex<JobPrototype>(jobId, out var job) ||
            !_cards.TryFindIdCard(ev.Mob, out var card) || !TryComp<PdaMessengerIdComponent>(card, out var messenger))
            return;

        var character = ev.Profile;
        var customization = character.Customization;
        ArrivalHairGradient? gradient = null;
        if (customization.HairGradientEnabled && customization.HairGradientColors.Count > 0)
        {
            var colors = customization.HairGradientColors;
            gradient = new ArrivalHairGradient(colors[0], colors.Count > 1 ? colors[1] : colors[0],
                customization.HairGradientStyle, customization.HairGradientOffset);
        }

        messenger.Portrait = new ArrivalPortraitSnapshot(character.Species, character.Sex, character.Appearance, job.ID, gradient);
        messenger.ChatOwner = ev.Player.UserId;
    }
}
