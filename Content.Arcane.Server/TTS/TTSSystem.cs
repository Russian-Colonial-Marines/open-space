using System.Threading;
using System.Threading.Tasks;
using Content.Trauma.Common.Language.Systems;
using Content.Server.Chat.Systems;
using Content.Server._Arcane.Telephone;
using Content.Server.Radio.EntitySystems;
using Content.Arcane.Common.Radio;
using Content.Server.Communications;
using Content.Shared.Station.Components;
using Content.Shared.Station.Systems;
using Content.Trauma.Common.Language;
using Content.Trauma.Common.Language.Components;
using Content.Arcane.Common.CCVar;
using Content.Arcane.Shared.TTS;
using Content.Shared.Chat;
using Content.Shared.Humanoid;
using Content.Shared.Holopad;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Ghost;
using Content.Shared.Ghost.Components;
using Content.Shared.TTS;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.TTS;

// ReSharper disable once InconsistentNaming
public sealed partial class TTSSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private TTSManager _ttsManager = default!;
    [Dependency] private SharedTransformSystem _xforms = default!;
    [Dependency] private CommonLanguageSystem _language = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private ExamineSystemShared _examineSystem = default!;

    private const int MaxMessageChars = 300;
    private bool _isEnabled;


    public override void Initialize()
    {
        InitializePreviewRateLimit();
        _cfg.OnValueChanged(ArcaneCVars.TTSEnabled, v => _isEnabled = v, true);

        SubscribeLocalEvent<TTSComponent, EntitySpokeEvent>(OnEntitySpoke, after: [typeof(RadioSystem), typeof(HeadsetSystem)]);
        SubscribeLocalEvent<TelephoneRelaySpeechComponent, EntitySpokeEvent>(OnRelaySpoke, after: [typeof(RadioSystem), typeof(HeadsetSystem)]);

        SubscribeLocalEvent<TransformSpeechEvent>(OnTransformSpeech);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _ttsManager.ResetCache();
            _pendingVoiceChange.Clear();
        });
        SubscribeLocalEvent<ActorComponent, TTSRadioPlayEvent>(OnTTSRadioPlayEvent);
        SubscribeLocalEvent<ActorComponent, IntrinsicRadioReceivedEvent>(OnIntrinsicRadioReceived);
        SubscribeLocalEvent<TTSAnnouncePlayEvent>(OnTTSAnnouncePlayEvent);
        SubscribeLocalEvent<CommunicationConsoleAnnouncementEvent>(OnConsoleAnnouncement);
        SubscribeLocalEvent<TTSComponent, HumanoidProfileAppliedEvent>(OnProfileApplied);
        SubscribeLocalEvent<TTSComponent, HumanoidProfileCaptureEvent>(OnProfileCaptured);
        SubscribeLocalEvent<PlayerDetachedEvent>(OnPlayerDetached);
        _roles.PlayerRolesUpdated += OnPlayerRolesUpdated;

        SubscribeNetworkEvent<RequestPreviewTTSEvent>(OnRequestPreviewTTS);

        SubscribeLocalEvent<TTSVoiceChangeOpenMenuEvent>(OnVoiceChangeMenu);
        SubscribeNetworkEvent<TTSVoiceChangeSelectedMessage>(OnVoiceChangeSelected);
    }

    public override void Shutdown()
    {
        _roles.PlayerRolesUpdated -= OnPlayerRolesUpdated;
        base.Shutdown();
    }

    private void OnEntitySpoke(EntityUid uid, TTSComponent component, EntitySpokeEvent args)
    {
        // A relayed voice is handled by OnRelaySpoke when the original speaker has a voice.
        if (TryComp<TelephoneRelaySpeechComponent>(uid, out var relay)
            && TryComp<TTSComponent>(relay.Source, out var original)
            && original.VoicePrototype is not null)
            return;

        PlaySpeech(uid, component, args, component.Effect);
    }

    private void OnRelaySpoke(EntityUid uid, TelephoneRelaySpeechComponent relay, EntitySpokeEvent args)
    {
        if (!TryComp<TTSComponent>(relay.Source, out var original) || original.VoicePrototype is null)
            return;

        var effect = HasComp<HolopadHologramComponent>(uid) ? "robotic" : original.Effect;
        PlaySpeech(uid, original, args, effect);
    }

    private void PlaySpeech(EntityUid uid, TTSComponent component, EntitySpokeEvent args, string? effect)
    {
        if (!_isEnabled || args.Message.Length > MaxMessageChars || !args.Language.SpeechOverride.RequireSpeech)
            return;

        var source = GetSpeechSource(uid);
        if (GetSpeechVoice(source, component) is not { } protoVoice)
            return;

        if (args.IsWhisper)
        {
            HandleWhisper(uid, source, args.Message, args.Language, protoVoice, effect);
            return;
        }

        HandleSay(uid, source, args.Message, args.Language, protoVoice, effect);
    }

    /// <summary>
    /// Reads a radio message to its receiver in the sender's voice. The sender does not hear their own message.
    /// </summary>
    public void PlayRadio(EntityUid receiver, EntityUid source, string message, LanguagePrototype language, int frequency)
    {
        source = GetSpeechSource(source);
        if (receiver == source
            || !TryComp<TTSComponent>(source, out var tts)
            || GetSpeechVoice(source, tts) is null
            || !_language.CanUnderstand(receiver, language.ID))
        {
            return;
        }

        var ev = new TTSRadioPlayEvent(message, language, source, frequency);
        RaiseLocalEvent(receiver, ref ev);
    }

    private void OnIntrinsicRadioReceived(Entity<ActorComponent> ent, ref IntrinsicRadioReceivedEvent args)
    {
        if (_prototypeManager.TryIndex<LanguagePrototype>(args.Language, out var language))
            PlayRadio(ent, args.MessageSource, args.Message, language, args.Frequency);
    }

    private void OnTTSRadioPlayEvent(EntityUid uid, ActorComponent comp, ref TTSRadioPlayEvent args)
    {
        if (!_isEnabled || args.Message.Length > MaxMessageChars)
            return;

        HandleReceiveRadio(args.Source, Filter.SinglePlayer(comp.PlayerSession), args.Message, TTSEffects.RadioHeadset, args.Language, args.Frequency);
    }

    private void OnProfileApplied(Entity<TTSComponent> ent, ref HumanoidProfileAppliedEvent args)
    {
        ent.Comp.VoicePrototype = args.Profile.TtsVoice;
    }

    private void OnProfileCaptured(Entity<TTSComponent> ent, ref HumanoidProfileCaptureEvent args)
    {
        if (ent.Comp.VoicePrototype is { } voice)
            args.Profile = args.Profile.WithTtsVoice(voice);
    }

    /// <summary>
    /// Reads a communications console announcement to everyone on the console's station, in the author's voice.
    /// </summary>
    private void OnConsoleAnnouncement(ref CommunicationConsoleAnnouncementEvent args)
    {
        if (_station.GetOwningStation(args.Uid) is not { } station
            || !TryComp<StationDataComponent>(station, out var data))
        {
            return;
        }

        var ev = new TTSAnnouncePlayEvent(args.Text, args.Sender, _station.GetInStation(data));
        RaiseLocalEvent(ref ev);
    }

    private void OnTTSAnnouncePlayEvent(ref TTSAnnouncePlayEvent args)
    {
        if (!_isEnabled || args.Sender is not { } sender)
            return;

        var source = GetSpeechSource(sender);
        var receivers = args.Receievers;
        var message = args.Message;
        Robust.Shared.Timing.Timer.Spawn(TimeSpan.FromSeconds(2), () => HandleReceiveRadio(source, receivers, message, TTSEffects.Announce));
    }

    private async void HandleReceiveRadio(EntityUid source, Filter filter, string message, string effect, LanguagePrototype? language = null, int? frequency = null)
    {
        if (!_isEnabled || TerminatingOrDeleted(source) ||
            !TryComp<TTSComponent>(source, out var component) ||
            GetSpeechVoice(source, component) is not { } voice)
            return;

        var soundData = await GenerateTTS(message, voice.Speaker, effect);
        if (soundData is null || !CanPlayVoice(source, voice))
            return;

        foreach (var recipient in filter.Recipients)
        {
            var uid = recipient.AttachedEntity;
            if (uid == null)
                continue;

            if (language != null && !_language.CanUnderstand(uid.Value, language.ID))
                continue;

            RaiseNetworkEvent(new PlayTTSEvent(soundData, null, false, frequency), recipient);
        }
    }

    private async void HandleSay(EntityUid uid, EntityUid source, string message, LanguagePrototype language, TTSVoicePrototype voice, string? effect)
    {
        var normal = await GenerateTTS(message, voice.Speaker, effect);
        if (normal is null || TerminatingOrDeleted(uid) || !CanPlayVoice(source, voice))
            return;

        var nilter = Filter.Empty();
        foreach (var session in Filter.Pvs(uid).Recipients)
        {
            if (!session.AttachedEntity.HasValue)
                continue;

            if (!message.EndsWith("!") && !InLocalChatRangeUnOccluded(uid, session.AttachedEntity.Value, ChatSystem.VoiceRange))
                continue;

            TryComp(session.AttachedEntity.Value, out LanguageSpeakerComponent? lang);
            if (_language.CanUnderstand(new(session.AttachedEntity.Value, lang), language.ID))
                nilter.AddPlayer(session);
        }

        RaiseNetworkEvent(new PlayTTSEvent(normal, GetNetEntity(uid)), nilter);
    }

    private async void HandleWhisper(EntityUid uid, EntityUid source, string message, LanguagePrototype language, TTSVoicePrototype voice, string? effect = null)
    {
        var normal = await GenerateTTS(message, voice.Speaker, effect);
        if (normal is null || TerminatingOrDeleted(uid) || !CanPlayVoice(source, voice))
            return;

        var xformQuery = GetEntityQuery<TransformComponent>();
        var sourcePos = _xforms.GetWorldPosition(xformQuery.GetComponent(uid), xformQuery);
        var nilter = Filter.Empty();
        foreach (var session in Filter.Pvs(uid).Recipients)
        {
            if (!session.AttachedEntity.HasValue)
                continue;

            var xform = xformQuery.GetComponent(session.AttachedEntity.Value);
            var distance = (sourcePos - _xforms.GetWorldPosition(xform, xformQuery)).Length();
            if (distance > ChatSystem.WhisperMuffledRange)
                continue;

            if (!InLocalChatRangeUnOccluded(uid, session.AttachedEntity.Value, ChatSystem.WhisperMuffledRange))
                continue;

            TryComp(session.AttachedEntity.Value, out LanguageSpeakerComponent? lang);
            if (_language.CanUnderstand(new(session.AttachedEntity.Value, lang), language.ID)
                && distance <= ChatSystem.WhisperClearRange)
                nilter.AddPlayer(session);
        }

        RaiseNetworkEvent(new PlayTTSEvent(normal, GetNetEntity(uid), true), nilter);
    }

    private bool InLocalChatRangeUnOccluded(EntityUid source, EntityUid listener, float range)
    {
        return HasComp<GhostHearingComponent>(listener)
            || _examineSystem.InRangeUnOccluded(source, listener, range);
    }

    private readonly Dictionary<string, Task<byte[]?>> _ttsTasks = new();
    private readonly SemaphoreSlim _lock = new(1, 1);

    private async Task<byte[]?> GenerateTTS(string text, string speaker, string? effect = null)
    {
        var textSanitized = Sanitize(text);
        if (string.IsNullOrEmpty(textSanitized))
            return null;

        if (char.IsLetter(textSanitized[^1]))
            textSanitized += ".";

        var taskKey = $"{textSanitized}_{speaker}_{effect}";

        await _lock.WaitAsync();
        Task<byte[]?> task;
        var owner = false;
        try
        {
            if (_ttsTasks.TryGetValue(taskKey, out var existing))
                task = existing;
            else
            {
                task = _ttsManager.ConvertTextToSpeech(speaker, textSanitized, effect);
                _ttsTasks[taskKey] = task;
                owner = true;
            }
        }
        finally
        {
            _lock.Release();
        }

        try
        {
            return await task;
        }
        finally
        {
            if (owner)
            {
                await _lock.WaitAsync();
                try { _ttsTasks.Remove(taskKey); }
                finally { _lock.Release(); }
            }
        }
    }
}
