using Content.OpenSpace.Shared.Radio;
using Content.Server.Radio.EntitySystems;
using Content.Shared.Emag.Components;
using Content.Shared.Emag.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Power;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Map;

namespace Content.OpenSpace.Server.Radio;

/// <summary>
/// Tunes existing radio microphones and speakers; RadioSystem remains the sole message transport.
/// </summary>
public sealed partial class HandheldRadioSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private RadioDeviceSystem _devices = default!;
    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private EmagSystem _emag = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;

    private HandheldRadioPlan _plan = default!;
    private readonly Dictionary<MapId, Dictionary<int, int>> _counts = new();
    private readonly HashSet<EntityUid> _pending = new();
    private bool _viewsDirty;

    public override void Initialize()
    {
        base.Initialize();
        _plan = new HandheldRadioPlan(_config);
        if (!_plan.Valid)
            Log.Error("Invalid handheld_radio server frequency plan. Handheld radios disabled until configuration is fixed and the server is restarted.");

        SubscribeLocalEvent<RadioReceiveAttemptEvent>(OnReceiveAttempt);
        InitializeUi();
        InitializeRelays();
    }

    [SubscribeLocalEvent]
    private void OnStartup(Entity<HandheldRadioTuningComponent> ent, ref ComponentStartup args)
    {
        _meta.AddFlag(ent, MetaDataFlags.ExtraTransformEvents);
    }

    [SubscribeLocalEvent]
    private void OnMapInit(Entity<HandheldRadioTuningComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.Frequency == 0)
            ent.Comp.Frequency = _plan.Default(ent.Comp.Profile);
        _pending.Add(ent);
    }

    [SubscribeLocalEvent]
    private void OnShutdown(Entity<HandheldRadioTuningComponent> ent, ref ComponentShutdown args)
    {
        SetIndex(ent.Comp, null);
        _pending.Remove(ent);
        _meta.RemoveFlag(ent, MetaDataFlags.ExtraTransformEvents);
        ForgetViewers(ent);
    }

    [SubscribeLocalEvent]
    private void OnRemoveFlag(Entity<HandheldRadioTuningComponent> ent, ref MetaFlagRemoveAttemptEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ToRemove &= ~MetaDataFlags.ExtraTransformEvents;
    }

    [SubscribeLocalEvent]
    private void OnMapChanged(Entity<HandheldRadioTuningComponent> ent, ref MapUidChangedEvent args)
    {
        _pending.Add(ent);
        _viewsDirty = true;
    }

    [SubscribeLocalEvent]
    private void OnPowerChanged(Entity<HandheldRadioTuningComponent> ent, ref PowerChangedEvent args)
    {
        _pending.Add(ent);
    }

    [SubscribeLocalEvent]
    private void OnPaused(Entity<HandheldRadioTuningComponent> ent, ref EntityPausedEvent args)
    {
        _pending.Add(ent);
        _viewsDirty = true;
    }

    [SubscribeLocalEvent]
    private void OnUnpaused(Entity<HandheldRadioTuningComponent> ent, ref EntityUnpausedEvent args)
    {
        _pending.Add(ent);
        _viewsDirty = true;
    }

    [SubscribeLocalEvent]
    private void OnEmag(Entity<HandheldRadioTuningComponent> ent, ref GotEmaggedEvent args)
    {
        if (!_plan.Valid || !_emag.CompareFlag(args.Type, EmagType.Interaction)
            || _emag.CheckFlag(ent, EmagType.Interaction))
            return;

        // EmagSystem owns the per-device marker, charge, sound and success feedback.
        args.Handled = true;
        _pending.Add(ent);
        _viewsDirty = true;
    }

    [SubscribeLocalEvent]
    private void OnEmagMarkerAdded(Entity<EmaggedComponent> ent, ref ComponentStartup args) => PermissionChanged(ent);

    [SubscribeLocalEvent]
    private void OnEmagMarkerRemoved(Entity<EmaggedComponent> ent, ref ComponentShutdown args) => PermissionChanged(ent);

    private void PermissionChanged(EntityUid uid)
    {
        if (!HasComp<HandheldRadioTuningComponent>(uid))
            return;

        _pending.Add(uid);
        _viewsDirty = true;
    }

    private bool CanUse(Entity<HandheldRadioTuningComponent> ent, HandheldRadioPlan.Band? band)
    {
        return band != null && (band.Profile == HandheldRadioProfile.Common
            || band.Profile == ent.Comp.Profile || _emag.CheckFlag(ent, EmagType.Interaction));
    }

    private bool Powered(EntityUid uid)
    {
        return !TerminatingOrDeleted(uid) && !MetaData(uid).EntityPaused
            && TryComp<RadioMicrophoneComponent>(uid, out var mic) && mic.Enabled
            && TryComp<RadioSpeakerComponent>(uid, out var speaker) && speaker.Enabled
            && (!(mic.PowerRequired || speaker.PowerRequired) || _power.IsPowered(uid));
    }

    private void SyncDevice(Entity<HandheldRadioTuningComponent> ent)
    {
        // Map/power/pause events can also be raised while a mapper is editing an uninitialized map.
        // Leave the serialized frequency untouched until the map is initialized.
        if (!_maps.IsInitialized(Transform(ent).MapUid))
        {
            SetIndex(ent.Comp, null);
            return;
        }

        var band = _plan.Find(ent.Comp.Frequency);
        if (!CanUse(ent, band))
        {
            ent.Comp.Frequency = _plan.Default(ent.Comp.Profile);
            band = _plan.Find(ent.Comp.Frequency);
        }

        if (band == null || !CanUse(ent, band) || !Powered(ent) || Transform(ent).MapID == MapId.Nullspace)
        {
            SetIndex(ent.Comp, null);
            return;
        }

        // ActiveRadio.Channels is server runtime membership, not the replicated speaker prototype channels.
        if (TryComp<ActiveRadioComponent>(ent, out var active)
            && (active.Channels.Count != 1 || !active.Channels.Contains(band.Carrier)))
        {
            active.Channels.Clear();
            active.Channels.Add(band.Carrier);
        }

        SetIndex(ent.Comp, (Transform(ent).MapID, ent.Comp.Frequency));
    }

    private void SetIndex(HandheldRadioTuningComponent comp, (MapId Map, int Frequency)? value)
    {
        if (comp.Indexed == value)
            return;

        if (comp.Indexed is {} old && _counts.TryGetValue(old.Map, out var previous)
            && previous.TryGetValue(old.Frequency, out var count))
        {
            if (count > 1)
                previous[old.Frequency] = count - 1;
            else
                previous.Remove(old.Frequency);
            if (previous.Count == 0)
                _counts.Remove(old.Map);
        }

        comp.Indexed = value;
        if (value is {} next)
        {
            if (!_counts.TryGetValue(next.Map, out var current))
                _counts.Add(next.Map, current = new());
            current[next.Frequency] = current.GetValueOrDefault(next.Frequency) + 1;
        }

        _viewsDirty = true;
    }

    [SubscribeLocalEvent]
    private void OnRoute(Entity<HandheldRadioTuningComponent> ent, ref RadioMicrophoneRouteEvent args)
    {
        var band = _plan.Find(ent.Comp.Frequency);
        if (band == null || !CanUse(ent, band) || !Powered(ent) || Transform(ent).MapID == MapId.Nullspace)
        {
            args.Cancelled = true;
            return;
        }

        args.Carrier = band.Carrier;
        // A band's default shares the pre-existing non-tunable channel, including its de-duplication.
        args.Subfrequency = ent.Comp.Frequency == band.Default ? null : ent.Comp.Frequency;
    }

    [SubscribeLocalEvent]
    private void OnSendAttempt(Entity<HandheldRadioTuningComponent> ent, ref RadioSendAttemptEvent args)
    {
        if (ent.Owner != args.RadioSource)
            return;

        var band = _plan.Find(ent.Comp.Frequency);
        // Non-default restricted slots are private device-to-device channels. Keep native default
        // and public radio recordings unchanged, but never publish private transmissions globally.
        if (band is { Profile: not HandheldRadioProfile.Common } && ent.Comp.Frequency != band.Default)
            args.SuppressReplay = true;

        if (band == null || args.Channel.ID != band.Carrier.Id || !CanUse(ent, band)
            || !Powered(ent) || Transform(ent).MapID == MapId.Nullspace)
            args.Cancelled = true;
    }

    private void OnReceiveAttempt(ref RadioReceiveAttemptEvent args)
    {
        // This broadcast hook also sees non-tunable receivers, including ReceiveAllChannels.
        var tunedTx = TryComp<HandheldRadioTuningComponent>(args.RadioSource, out var source);
        var tunedRx = TryComp<HandheldRadioTuningComponent>(args.RadioReceiver, out var receiver);
        if (!tunedTx && !tunedRx)
            return;

        if (tunedRx)
        {
            var band = _plan.Find(receiver!.Frequency);
            if (band == null || !Powered(args.RadioReceiver) || !CanUse((args.RadioReceiver, receiver), band)
                || band.Carrier.Id != args.Channel.ID || Transform(args.RadioReceiver).MapID == MapId.Nullspace
                || receiver.Frequency != (tunedTx ? source!.Frequency : band.Default))
                args.Cancelled = true;
            return;
        }

        // Custom slots are device-to-device even when they use the same physical radio carrier.
        // Default slots retain native channel membership and the legacy ReceiveAllChannels privilege.
        var txBand = _plan.Find(source!.Frequency);
        if (txBand == null || source.Frequency != txBand.Default
            || !TryComp<ActiveRadioComponent>(args.RadioReceiver, out var active)
            || !active.ReceiveAllChannels && !active.Channels.Contains(txBand.Carrier))
            args.Cancelled = true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        foreach (var uid in _pending)
        {
            if (!TerminatingOrDeleted(uid) && TryComp<HandheldRadioTuningComponent>(uid, out var device))
                SyncDevice((uid, device));
        }

        _pending.Clear();
        MaintainViewers();
        SyncInitialSnapshots();
        if (!_viewsDirty)
            return;
        _viewsDirty = false;
        RefreshViewers();
    }

    [SubscribeLocalEvent]
    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        // GameTicker flushes all entities immediately after this event.
        _counts.Clear();
        _pending.Clear();
        _viewers.Clear();
        _initialSnapshots.Clear();
        _nextRequest.Clear();
        _nextMutation.Clear();
        _nextViewerCheck = default;
        _viewsDirty = false;
    }
}
