using Content.Arcane.Common.Sponsors;
using Content.Arcane.Server.DiscordRoles;
using Content.Arcane.Shared.DiscordRoles;
using Content.Arcane.Shared.TTS;
using Content.Server._Arcane.Telephone;
using Content.Server.Preferences.Managers;
using Content.Shared.Humanoid;
using Content.Shared.Preferences;
using Content.Shared.TTS;
using Robust.Shared.Player;

namespace Content.Arcane.Server.TTS;

public sealed partial class TTSSystem
{
    [Dependency] private DiscordRoleManager _roles = default!;
    [Dependency] private IServerPreferencesManager _preferences = default!;

    private TTSVoicePrototype? GetSpeechVoice(EntityUid source, TTSComponent component)
    {
        if (!_prototypeManager.TryIndex(component.VoicePrototype, out var voice))
            return null;

        source = GetSpeechSource(source);
        if (TerminatingOrDeleted(source))
            return null;

        if (CanPlayVoice(source, voice))
            return voice;

        return _prototypeManager.Index(GetFallbackVoice(source, voice));
    }

    private EntityUid GetSpeechSource(EntityUid source) =>
        TryComp<TelephoneRelaySpeechComponent>(source, out var relay) ? relay.Source ?? source : source;

    private bool CanPlayVoice(EntityUid source, TTSVoicePrototype voice) =>
        !TerminatingOrDeleted(source) &&
        (!voice.Sponsor ||
         TryComp<ActorComponent>(source, out var actor) && CanSelectVoice(voice, actor.PlayerSession));

    private bool CanSelectVoice(TTSVoicePrototype voice, ICommonSession session) =>
        !voice.Sponsor || _roles.HasRole(session, DiscordRole.SponsorTier3);

    private void OnPlayerRolesUpdated(ICommonSession session)
    {
        if (!_roles.HasLoadedRoles(session))
            return;

        if (_preferences.TryGetCachedPreferences(session.UserId, out var preferences))
        {
            var allowed = SponsorPrototypes.Get(session);
            foreach (var profile in preferences.Characters.Values)
                profile.ValidateTtsVoice(_prototypeManager, allowed);
        }
    }

    private ProtoId<TTSVoicePrototype> GetFallbackVoice(EntityUid uid, TTSVoicePrototype voice)
    {
        var sex = TryComp<HumanoidProfileComponent>(uid, out var humanoid) ? humanoid.Sex : voice.Sex;
        return HumanoidCharacterProfile.PublicTtsVoice(sex, _prototypeManager);
    }
}
