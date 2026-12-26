using System.Linq;
using Content.OpenSpace.Shared.Radio;
using Content.Shared.ActionBlocker;
using Content.Shared.Emag.Systems;
using Content.Shared.Ghost.Components;
using Content.Shared.Interaction;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.OpenSpace.Server.Radio;

public sealed partial class HandheldRadioSystem
{
    private const HandheldRadioUiKey Key = HandheldRadioUiKey.Key;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private ActionBlockerSystem _actions = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IGameTiming _uiTime = default!;

    private static readonly TimeSpan InitialSyncInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MutationCooldown = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ViewerCheckInterval = TimeSpan.FromMilliseconds(250);

    // Last authorized snapshot per open viewer; never a UserInterfaceComponent state (PVS-visible).
    private readonly Dictionary<(EntityUid Radio, EntityUid Actor), HandheldRadioUiState> _viewers = new();
    private readonly Dictionary<(EntityUid Radio, EntityUid Actor), TimeSpan> _initialSnapshots = new();
    private readonly Dictionary<(EntityUid Radio, EntityUid Actor), TimeSpan> _nextRequest = new();
    private readonly Dictionary<(EntityUid Radio, EntityUid Actor), TimeSpan> _nextMutation = new();
    private TimeSpan _nextViewerCheck;

    private void InitializeUi()
    {
        SubscribeLocalEvent<HandheldRadioTuningComponent, HandheldRadioRequestStateMessage>(OnRequest);
        SubscribeLocalEvent<HandheldRadioTuningComponent, HandheldRadioSetPowerMessage>(OnSetPower);
        SubscribeLocalEvent<HandheldRadioTuningComponent, HandheldRadioTuneMessage>(OnTune);
        SubscribeLocalEvent<HandheldRadioTuningComponent, BoundUIOpenedEvent>(OnOpen);
        SubscribeLocalEvent<HandheldRadioTuningComponent, BoundUIClosedEvent>(OnClose);
        SubscribeLocalEvent<PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<PlayerDetachedEvent>(OnPlayerDetached);
    }

    private bool CanControl(EntityUid radio, EntityUid actor)
    {
        return !TerminatingOrDeleted(radio) && !TerminatingOrDeleted(actor)
            && HasComp<ActorComponent>(actor) && !HasComp<GhostComponent>(actor)
            && _ui.IsUiOpen(radio, Key, actor) && _actions.CanInteract(actor, radio)
            && _interaction.InRangeAndAccessible(actor, radio);
    }

    private void OnOpen(Entity<HandheldRadioTuningComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (args.UiKey is HandheldRadioUiKey.Key)
            QueueInitialSnapshot(ent, args.Actor);
    }

    private void QueueInitialSnapshot(EntityUid radio, EntityUid actor)
    {
        // Client prediction may mount the window before the server sees the open; allow the
        // replicated Actors field to reach the client before this initial private message.
        _initialSnapshots[(radio, actor)] = _uiTime.CurTime + InitialSyncInterval;
    }

    private void OnRequest(Entity<HandheldRadioTuningComponent> ent, ref HandheldRadioRequestStateMessage args)
    {
        if (args.UiKey is not HandheldRadioUiKey.Key || !TryBeginSnapshot(ent, args.Actor))
            return;

        // An authorized client request can replace the queued initial response. If necessary
        // the client retries after the same cooldown. Passive refreshes remain change-only.
        _initialSnapshots.Remove((ent.Owner, args.Actor));
        SendChanged(ent, args.Actor, force: true);
    }

    private bool TryBeginSnapshot(EntityUid radio, EntityUid actor)
    {
        var key = (radio, actor);
        if (_nextRequest.TryGetValue(key, out var next) && next > _uiTime.CurTime)
            return false;
        if (!CanControl(radio, actor))
            return false;

        // Both explicit requests and automatic initial snapshots consume the same budget.
        _nextRequest[key] = _uiTime.CurTime + InitialSyncInterval;
        return true;
    }

    private void SyncInitialSnapshots()
    {
        if (_initialSnapshots.Count == 0)
            return;

        foreach (var key in _initialSnapshots.Where(entry => entry.Value <= _uiTime.CurTime)
                     .Select(entry => entry.Key).ToArray())
        {
            if (_nextRequest.TryGetValue(key, out var next) && next > _uiTime.CurTime)
            {
                _initialSnapshots[key] = next;
                continue;
            }

            _initialSnapshots.Remove(key);
            if (TryComp<HandheldRadioTuningComponent>(key.Radio, out var device)
                && TryBeginSnapshot(key.Radio, key.Actor))
                SendChanged((key.Radio, device), key.Actor, force: true);
        }
    }

    private bool TryBeginMutation(EntityUid radio, BoundUserInterfaceMessage message)
    {
        if (message.UiKey is not HandheldRadioUiKey.Key)
            return false;

        var key = (radio, message.Actor);
        if (_nextMutation.TryGetValue(key, out var next) && next > _uiTime.CurTime)
            return false;
        if (!CanControl(radio, message.Actor))
            return false;

        // Both valid and invalid commands consume the shared mutation budget. A burst is
        // dropped silently, rather than producing a stream of rejection messages.
        _nextMutation[key] = _uiTime.CurTime + MutationCooldown;
        return true;
    }

    private void OnSetPower(Entity<HandheldRadioTuningComponent> ent, ref HandheldRadioSetPowerMessage args)
    {
        if (!TryBeginMutation(ent, args))
            return;

        if (!TryComp<RadioMicrophoneComponent>(ent, out var mic) || !TryComp<RadioSpeakerComponent>(ent, out var speaker)
            || args.Powered && !CanUse(ent, _plan.Find(ent.Comp.Frequency)))
        {
            CompleteMutation(ent, args.Actor, args.RequestId, false);
            return;
        }

        if (mic.Enabled != args.Powered || speaker.Enabled != args.Powered)
        {
            _devices.SetMicrophoneEnabled((ent.Owner, mic), args.Actor, args.Powered, quiet: true);
            _devices.SetSpeakerEnabled((ent.Owner, speaker), args.Actor, args.Powered, quiet: true);
            SyncDevice(ent);
            _viewsDirty = true;
        }

        CompleteMutation(ent, args.Actor, args.RequestId, Powered(ent) == args.Powered);
    }

    private void OnTune(Entity<HandheldRadioTuningComponent> ent, ref HandheldRadioTuneMessage args)
    {
        if (!TryBeginMutation(ent, args))
            return;

        if (!Powered(ent) || !CanUse(ent, _plan.Find(args.Frequency)))
        {
            CompleteMutation(ent, args.Actor, args.RequestId, false);
            return;
        }

        if (ent.Comp.Frequency != args.Frequency)
        {
            ent.Comp.Frequency = args.Frequency;
            SyncDevice(ent);
        }

        CompleteMutation(ent, args.Actor, args.RequestId, true);
    }

    private void CompleteMutation(Entity<HandheldRadioTuningComponent> ent, EntityUid actor, int requestId, bool accepted)
    {
        // Revalidate at the point of disclosure. Engine power or interaction events can change
        // access during a command, and only the original authorized actor gets its result.
        if (!CanControl(ent, actor))
            return;

        var state = GetState(ent);
        _viewers[(ent.Owner, actor)] = state;
        var message = new HandheldRadioMutationResultMessage(requestId, accepted, state);
        _ui.ServerSendUiMessage(ent.Owner, Key, message, actor);
    }

    private void OnClose(Entity<HandheldRadioTuningComponent> ent, ref BoundUIClosedEvent args)
    {
        if (args.UiKey is HandheldRadioUiKey.Key)
            ForgetViewer((ent, args.Actor));
    }

    private void OnPlayerAttached(PlayerAttachedEvent args)
    {
        foreach (var (radio, key) in _ui.GetActorUis(args.Entity))
        {
            if (key is HandheldRadioUiKey.Key && HasComp<HandheldRadioTuningComponent>(radio))
                QueueInitialSnapshot(radio, args.Entity);
        }
    }

    private void OnPlayerDetached(PlayerDetachedEvent args)
    {
        // The engine may recreate the client's window while preserving an open server-side BUI.
        ForgetViewers(key => key.Actor == args.Entity);
        ForgetLimits(key => key.Actor == args.Entity);
    }

    private void ForgetViewer((EntityUid Radio, EntityUid Actor) key)
    {
        _viewers.Remove(key);
        _initialSnapshots.Remove(key);
    }

    private void ForgetViewers(Func<(EntityUid Radio, EntityUid Actor), bool> predicate)
    {
        foreach (var key in _viewers.Keys.Concat(_initialSnapshots.Keys)
                     .Where(predicate).Distinct().ToArray())
            ForgetViewer(key);
    }

    private void ForgetViewers(EntityUid radio)
    {
        ForgetViewers(key => key.Radio == radio);
        ForgetLimits(key => key.Radio == radio);
    }

    private void ForgetLimits(Func<(EntityUid Radio, EntityUid Actor), bool> predicate)
    {
        foreach (var key in _nextRequest.Keys.Where(predicate).ToArray())
            _nextRequest.Remove(key);
        foreach (var key in _nextMutation.Keys.Where(predicate).ToArray())
            _nextMutation.Remove(key);
    }

    private void MaintainViewers()
    {
        // Validate and close stale windows on a schedule independent of occupied frequencies.
        // Otherwise an invisible reserved-channel change could cause an observable BUI close.
        if (_uiTime.CurTime < _nextViewerCheck)
            return;

        _nextViewerCheck = _uiTime.CurTime + ViewerCheckInterval;
        foreach (var key in _viewers.Keys.ToArray())
        {
            if (CanControl(key.Radio, key.Actor) && HasComp<HandheldRadioTuningComponent>(key.Radio))
                continue;

            ForgetViewer(key);
            if (!TerminatingOrDeleted(key.Radio) && _ui.IsUiOpen(key.Radio, Key, key.Actor))
                _ui.CloseUi(key.Radio, Key, key.Actor);
        }

        // Closing and reopening a BUI cannot reset either short cooldown.
        foreach (var key in _nextRequest.Where(entry => entry.Value <= _uiTime.CurTime).Select(entry => entry.Key).ToArray())
            _nextRequest.Remove(key);
        foreach (var key in _nextMutation.Where(entry => entry.Value <= _uiTime.CurTime).Select(entry => entry.Key).ToArray())
            _nextMutation.Remove(key);
    }

    private void RefreshViewers()
    {
        foreach (var key in _viewers.Keys.ToArray())
        {
            if (CanControl(key.Radio, key.Actor) && TryComp<HandheldRadioTuningComponent>(key.Radio, out var device))
                SendChanged((key.Radio, device), key.Actor);
        }
    }

    private void SendChanged(Entity<HandheldRadioTuningComponent> ent, EntityUid actor, bool force = false)
    {
        var key = (ent.Owner, actor);
        var state = GetState(ent);
        if (!force && _viewers.TryGetValue(key, out var old) && old.Powered == state.Powered
            && old.Frequency == state.Frequency && old.Emagged == state.Emagged
            && old.AllowedRanges.AsSpan().SequenceEqual(state.AllowedRanges)
            && old.Frequencies.AsSpan().SequenceEqual(state.Frequencies))
            return;

        _viewers[key] = state;
        _ui.ServerSendUiMessage(ent.Owner, Key, new HandheldRadioSnapshotMessage(state), actor);
    }

    /// <summary>
    /// Device-scoped diagnostic snapshot. Does not publish any data to the network.
    /// </summary>
    public HandheldRadioUiState GetState(EntityUid radio) =>
        GetState((radio, Comp<HandheldRadioTuningComponent>(radio)));

    private HandheldRadioUiState GetState(Entity<HandheldRadioTuningComponent> ent)
    {
        var current = CanUse(ent, _plan.Find(ent.Comp.Frequency)) ? ent.Comp.Frequency : _plan.Default(ent.Comp.Profile);
        var local = Transform(ent).MapID;
        var powered = Powered(ent) && _plan.Valid;
        var emagged = _emag.CheckFlag(ent, EmagType.Interaction);
        var allowedRanges = _plan.GetAllowedRanges(band => CanUse(ent, band));
        if (!powered || local == MapId.Nullspace)
            return new HandheldRadioUiState(powered, current, allowedRanges, [], emagged);

        var visible = new Dictionary<int, HandheldRadioFrequencyRow>();
        bool? localRelay = null;
        foreach (var (map, counts) in _counts)
        {
            bool? remoteRelay = null;
            foreach (var (frequency, count) in counts)
            {
                var band = _plan.Find(frequency);
                if (band == null || !CanUse(ent, band))
                    continue;

                // Same rule as RadioSystem: non-long-range traffic crosses maps only via powered transmitters.
                if (map != local && !ProtoMan.Index<RadioChannelPrototype>(band.Carrier).LongRange)
                {
                    localRelay ??= _radio.HasActiveTransmitter(local);
                    if (!localRelay.Value)
                        continue;
                    remoteRelay ??= _radio.HasActiveTransmitter(map);
                    if (!remoteRelay.Value)
                        continue;
                }

                var total = visible.GetValueOrDefault(frequency).Count + count;
                visible[frequency] = new HandheldRadioFrequencyRow(frequency, total, band.Profile != HandheldRadioProfile.Common);
            }
        }

        return new HandheldRadioUiState(powered, current, allowedRanges,
            visible.Values.OrderBy(row => row.Frequency).ToArray(), emagged);
    }
}
