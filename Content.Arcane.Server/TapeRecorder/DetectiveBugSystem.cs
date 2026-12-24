using Content.Arcane.Shared.TapeRecorder;
using Content.Goobstation.Server.TapeRecorder;
using Content.Goobstation.Shared.TapeRecorder;
using Content.Shared._Arcane.TapeRecorder;
using Content.Shared.Access;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Arcane.Server.TapeRecorder;

public sealed partial class DetectiveBugSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private ExamineSystemShared _examine = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private TapeRecorderSystem _recorder = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private ActionBlockerSystem _actions = default!;

    private static readonly ProtoId<AccessLevelPrototype> Security = "Security";
    private const float HearingRange = 3f;
    private const float RecorderCueRange = 4f;
    private const float SignalRange = 18f;
    private readonly Dictionary<EntityUid, EntityUid> _receiversByBug = new();
    private readonly Dictionary<EntityUid, EntityUid> _bugsByReceiver = new();
    private readonly HashSet<Entity<ActiveTapeRecorderComponent>> _nearbyRecorders = new();
    private readonly HashSet<Entity<DetectiveBugComponent>> _nearbyBugs = new();
    private readonly HashSet<Entity<HandsComponent>> _nearbyHolders = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DetectiveBugComponent, InteractUsingEvent>(OnPair);
        SubscribeLocalEvent<DetectiveBugComponent, UseInHandEvent>(OnToggle);
        SubscribeLocalEvent<DetectiveBugComponent, ListenEvent>(OnListen);
        SubscribeLocalEvent<TapeRecorderComponent, ListenEvent>(OnLocalRecorderSpeech);
        SubscribeLocalEvent<TapeRecorderComponent, TapeRecordingFullEvent>(OnTapeFull);
        SubscribeLocalEvent<DetectiveBugComponent, ExaminedEvent>(OnExamineBug);
        SubscribeLocalEvent<TapeRemoteReceiverComponent, ExaminedEvent>(OnExamineReceiver);
        SubscribeLocalEvent<DetectiveBugComponent, EntityTerminatingEvent>(OnBugTerminating);
        SubscribeLocalEvent<TapeRemoteReceiverComponent, EntityTerminatingEvent>(OnReceiverTerminating);
        SubscribeLocalEvent<AudibleTapeEvent>(OnAudibleSound);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _receiversByBug.Clear();
            _bugsByReceiver.Clear();
        });
    }

    private void OnPair(Entity<DetectiveBugComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !HasComp<TapeRemoteReceiverComponent>(args.Used)
            || !_hands.IsHolding(args.User, args.Used) || !_actions.CanInteract(args.User, ent)
            || !_interaction.InRangeUnobstructed(args.User, ent.Owner))
            return;

        args.Handled = true;
        if (!_access.FindAccessTags(args.User).Contains(Security))
        {
            _popup.PopupEntity(Loc.GetString("arcane-bug-no-access"), ent, args.User);
            return;
        }

        if (_receiversByBug.TryGetValue(ent, out var previousReceiver) && previousReceiver == args.Used)
        {
            UnpairBug(ent);
            _popup.PopupEntity(Loc.GetString("arcane-bug-unpaired"), ent, args.User);
            return;
        }

        UnpairReceiver(args.Used);
        UnpairBug(ent);
        _receiversByBug.Add(ent, args.Used);
        _bugsByReceiver.Add(args.Used, ent);
        _popup.PopupEntity(Loc.GetString("arcane-bug-paired"), ent, args.User);
    }

    private void OnToggle(Entity<DetectiveBugComponent> ent, ref UseInHandEvent args)
    {
        if (args.Handled || !_hands.IsHolding(args.User, ent) || !_actions.CanInteract(args.User, ent))
            return;

        args.Handled = true;
        ent.Comp.Enabled = !ent.Comp.Enabled;
        _popup.PopupEntity(Loc.GetString(ent.Comp.Enabled ? "arcane-bug-enabled" : "arcane-bug-disabled"), ent, args.User);
    }

    private void UnpairBug(EntityUid bug)
    {
        if (_receiversByBug.Remove(bug, out var receiver))
            _bugsByReceiver.Remove(receiver);
    }

    private void UnpairReceiver(EntityUid receiver)
    {
        if (_bugsByReceiver.Remove(receiver, out var bug))
            _receiversByBug.Remove(bug);
    }

    private void OnBugTerminating(Entity<DetectiveBugComponent> ent, ref EntityTerminatingEvent args) => UnpairBug(ent);
    private void OnReceiverTerminating(Entity<TapeRemoteReceiverComponent> ent, ref EntityTerminatingEvent args) => UnpairReceiver(ent);

    private bool HasSignal(Entity<DetectiveBugComponent> bug, EntityUid receiver)
    {
        if (!bug.Comp.Enabled || _containers.IsEntityInContainer(bug.Owner))
            return false;

        var from = Transform(bug);
        var to = Transform(receiver);
        return from.MapID != MapId.Nullspace && from.MapID == to.MapID
            && (_transform.GetWorldPosition(from) - _transform.GetWorldPosition(to)).LengthSquared() <= SignalRange * SignalRange;
    }

    private void OnExamineBug(Entity<DetectiveBugComponent> ent, ref ExaminedEvent args)
    {
        args.PushText(Loc.GetString(ent.Comp.Enabled ? "arcane-bug-enabled" : "arcane-bug-disabled"));
    }

    private void OnExamineReceiver(Entity<TapeRemoteReceiverComponent> ent, ref ExaminedEvent args)
    {
        var key = !_bugsByReceiver.TryGetValue(ent, out var bug) || !TryComp<DetectiveBugComponent>(bug, out var comp)
            ? "arcane-bug-unpaired"
            : HasSignal((bug, comp), ent) ? "arcane-bug-signal" : "arcane-bug-no-signal";
        args.PushText(Loc.GetString(key));
    }

    private void OnLocalRecorderSpeech(Entity<TapeRecorderComponent> ent, ref ListenEvent args)
    {
        if (!_recorder.IsRecording(ent) || HasComp<TapeRemoteReceiverComponent>(ent)
            || !CanRecordSpeech(args) || !TryComp<ActiveListenerComponent>(ent, out var listener)
            || !CanHear(ent, args.Source, listener.Range))
            return;

        _recorder.RecordSpeech(ent, args);
    }

    private void OnListen(Entity<DetectiveBugComponent> ent, ref ListenEvent args)
    {
        if (TryGetRecordingReceiver(ent, out var receiver) && CanRecordSpeech(args)
            && CanHear(ent, args.Source, HearingRange))
            _recorder.RecordSpeech(receiver, args);
    }

    private bool CanRecordSpeech(ListenEvent args)
        => !args.IsRadioTransmission && ProtoMan.TryIndex(args.Language, out var language)
           && language.SpeechOverride.RequireSpeech;

    private bool TryGetRecordingReceiver(Entity<DetectiveBugComponent> bug, out Entity<TapeRecorderComponent> receiver)
    {
        receiver = default;
        if (!_receiversByBug.TryGetValue(bug, out var uid) || Paused(uid)
            || !TryComp<TapeRecorderComponent>(uid, out var recorder) || !_recorder.IsRecording((uid, recorder))
            || !HasSignal(bug, uid))
            return false;

        receiver = (uid, recorder);
        return true;
    }

    private void OnAudibleSound(ref AudibleTapeEvent args)
    {
        if (args.Range <= 0f || Count<ActiveTapeRecorderComponent>() == 0)
            return;

        var origin = _transform.GetMapCoordinates(args.Source);
        var range = Math.Min(RecorderCueRange, args.Range);
        _nearbyRecorders.Clear();
        _lookup.GetEntitiesInRange(origin, range, _nearbyRecorders, LookupFlags.All | LookupFlags.Approximate);

        // The grid lookup indexes the holder, not the held item. Discover those separately
        // without walking the contents of every nearby entity.
        _nearbyHolders.Clear();
        _lookup.GetEntitiesInRange(origin, range, _nearbyHolders, LookupFlags.Uncontained | LookupFlags.Approximate);
        foreach (var (holder, hands) in _nearbyHolders)
        {
            foreach (var held in _hands.EnumerateHeld((holder, hands)))
            {
                if (TryComp<ActiveTapeRecorderComponent>(held, out var active))
                    _nearbyRecorders.Add((held, active));
            }
        }

        foreach (var (uid, _) in _nearbyRecorders)
        {
            if (Paused(uid) || HasComp<TapeRemoteReceiverComponent>(uid)
                || !TryComp<TapeRecorderComponent>(uid, out var recorder) || !_recorder.IsRecording((uid, recorder))
                || !TryComp<ActiveListenerComponent>(uid, out var listener)
                || !CanHear(uid, args.Source, Math.Min(range, listener.Range)))
                continue;

            RecordCue((uid, recorder), args);
        }

        if (_receiversByBug.Count == 0)
            return;

        range = Math.Min(HearingRange, args.Range);
        _nearbyBugs.Clear();
        _lookup.GetEntitiesInRange(origin, range, _nearbyBugs, LookupFlags.Uncontained | LookupFlags.Approximate);
        foreach (var bug in _nearbyBugs)
        {
            if (!Paused(bug) && TryGetRecordingReceiver(bug, out var receiver) && CanHear(bug, args.Source, range))
                RecordCue(receiver, args);
        }
    }

    private void RecordCue(Entity<TapeRecorderComponent> recorder, AudibleTapeEvent args)
        => _recorder.RecordCue(recorder, args.Transcript);

    private bool CanHear(EntityUid endpoint, EntityUid source, float range)
    {
        if (range <= 0f || endpoint == source)
            return false;

        var receiver = _transform.GetMapCoordinates(endpoint);
        var origin = _transform.GetMapCoordinates(source);
        return _examine.InRangeUnOccluded(receiver, origin, range, predicate: null) &&
               _interaction.InRangeUnobstructed(receiver, origin, range, (CollisionGroup) _audio.OcclusionCollisionMask,
                   predicate: uid => uid == endpoint || uid == source);
    }

    private void OnTapeFull(Entity<TapeRecorderComponent> ent, ref TapeRecordingFullEvent args)
        => _popup.PopupEntity(Loc.GetString("arcane-tape-full"), ent);
}
