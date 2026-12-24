using System.Linq;
using System.Text;
using Content.Arcane.Shared.Forensics;
using Content.Server.Power.EntitySystems;
using Content.Shared._Arcane.Forensics;
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Forensics;
using Content.Shared.Forensics.Components;
using Content.Shared.Forensics.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Popups;
using Content.Shared.Power;
using Content.Shared.Tag;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Arcane.Server.Forensics;

public sealed partial class ArcaneForensicHistorySystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private ForensicsSystem _forensics = default!;
    [Dependency] private ArcaneForensicCleaningSystem _cleaning = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ArcaneForensicFingerprintSystem _fingerprints = default!;

    private readonly HashSet<EntityUid> _analyzing = [];

    public const int Limit = 20;
    private const int PerKindLimit = 12;
    private const int ValueLimit = 128;
    private const ForensicScannerUiKey Key = ForensicScannerUiKey.Key;
    private const string SampleSlot = ArcaneForensicMicroscopeComponent.SampleSlot;
    private static readonly TimeSpan RequestCooldown = TimeSpan.FromMilliseconds(125);
    private static readonly ProtoId<TagPrototype> ScanSolutions = "DNASolutionScannable";
    private static readonly SoundPathSpecifier PrintSound = new("/Audio/Machines/short_print_and_rip.ogg");

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ArcaneForensicHistoryComponent, BoundUIOpenedEvent>(OnOpen);
        SubscribeLocalEvent<ArcaneForensicHistoryComponent, BoundUIClosedEvent>(OnClose);
        Subs.BuiEvents<ArcaneForensicHistoryComponent>(Key, s => s.Event<ForensicHistoryCommand>(OnCommand));
        SubscribeLocalEvent<ArcaneForensicHistoryComponent, ForensicScannerScanCompletedEvent>(OnScan);
        SubscribeLocalEvent<ArcaneForensicMicroscopeComponent, EntInsertedIntoContainerMessage>(OnMicroscopeInsert);
        SubscribeLocalEvent<ArcaneForensicMicroscopeComponent, EntRemovedFromContainerMessage>(OnMicroscopeRemove);
        SubscribeLocalEvent<ArcaneForensicMicroscopeComponent, AnchorStateChangedEvent>(OnMicroscopeAnchor);
        SubscribeLocalEvent<ArcaneForensicMicroscopeComponent, PowerChangedEvent>(OnMicroscopePower);
        SubscribeLocalEvent<ArcaneForensicMicroscopeComponent, ArcaneAnalyzeEvidenceDoAfterEvent>(OnAnalysis);
        SubscribeLocalEvent<ArcaneFieldSampleComponent, AfterInteractEvent>(OnCollect);
        SubscribeLocalEvent<ArcaneFieldSampleComponent, ExaminedEvent>(OnExamineSample);
        SubscribeLocalEvent<ArcaneFieldSampleComponent, ArcaneCollectEvidenceDoAfterEvent>(OnCollected);
        SubscribeLocalEvent<ArcaneCollectedSampleComponent, AnalyzedBloodSampleQuery>(OnBloodSampleQuery);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private bool CanReach(EntityUid user, EntityUid target)
        => !TerminatingOrDeleted(user) && !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target) &&
           _blocker.CanInteract(user, target) &&
           (_hands.IsHolding(user, target) ||
            _interaction.IsAccessible(user, target) && _interaction.InRangeUnobstructed(user, target));

    private bool CanUse(EntityUid instrument, EntityUid user)
        => CanReach(user, instrument) && (HasComp<ArcaneForensicMicroscopeComponent>(instrument)
            ? Transform(instrument).Anchored
            : _hands.IsHolding(user, instrument));

    private bool CanAnalyze(EntityUid microscope)
        => TryComp<ArcaneForensicMicroscopeComponent>(microscope, out var component) &&
           !component.Analyzing && _power.IsPowered(microscope) &&
           _slots.GetItemOrNull(microscope, SampleSlot) is { } uid &&
           HasComp<ArcaneCollectedSampleComponent>(uid);

    private void OnOpen(Entity<ArcaneForensicHistoryComponent> instrument, ref BoundUIOpenedEvent args)
    {
        if (!args.UiKey.Equals(Key))
            return;

        if (!CanUse(instrument, args.Actor))
        {
            _ui.CloseUi(instrument.Owner, Key, args.Actor);
            return;
        }

        instrument.Comp.Viewers[args.Actor] = new ForensicHistoryViewer();
        Send(instrument, args.Actor);
    }

    private void OnClose(Entity<ArcaneForensicHistoryComponent> instrument, ref BoundUIClosedEvent args)
    {
        if (args.UiKey.Equals(Key))
            instrument.Comp.Viewers.Remove(args.Actor);
    }

    private void OnCommand(Entity<ArcaneForensicHistoryComponent> instrument, ref ForensicHistoryCommand args)
    {
        var user = args.Actor;
        if (!_ui.IsUiOpen(instrument.Owner, Key, user) ||
            !instrument.Comp.Viewers.TryGetValue(user, out var view))
            return;

        if (!CanUse(instrument, user))
        {
            if (args.Action == ForensicHistoryAction.Select && args.SelectionRequest > 0)
                _ui.CloseUi(instrument.Owner, Key, user);
            return;
        }

        if (args.Action == ForensicHistoryAction.Select && args.Entry == 0)
        {
            // Initial snapshots carry 0; recovery echoes a positive, new request ID.
            var request = Math.Max(0, args.SelectionRequest);
            ref var nextSync = ref (request > 0 ? ref view.NextSelectionSync : ref view.NextSync);
            if (nextSync <= _timing.RealTime)
            {
                nextSync = _timing.RealTime + TimeSpan.FromMilliseconds(400);
                Send(instrument, user, request);
            }
            return;
        }

        if (args.Action is ForensicHistoryAction.Print or ForensicHistoryAction.CompareControl &&
            (args.Entry != view.Selected || Find(instrument.Comp, args.Entry) == null))
            return;

        ref var nextRequest = ref (args.Action == ForensicHistoryAction.Select ? ref view.NextSelection : ref view.NextRequest);
        if (nextRequest > _timing.RealTime)
        {
            if (args.Action == ForensicHistoryAction.Select && args.SelectionRequest > 0)
                _ui.ServerSendUiMessage(instrument.Owner, Key, new ForensicHistorySelectionRejected(args.SelectionRequest), user);
            return;
        }

        nextRequest = _timing.RealTime + RequestCooldown;
        switch (args.Action)
        {
            case ForensicHistoryAction.Select:
                if (Find(instrument.Comp, args.Entry) != null)
                    view.Selected = args.Entry;
                Send(instrument, user, args.SelectionRequest);
                break;
            case ForensicHistoryAction.Print:
                if (args.Entry == view.Selected && Find(instrument.Comp, args.Entry) is { } selected)
                    Print(instrument, user, selected);
                break;
            case ForensicHistoryAction.Clear:
                if (instrument.Comp.Version != args.Version)
                {
                    Send(instrument, user);
                    return;
                }

                instrument.Comp.Entries.Clear();
                instrument.Comp.Version++;
                Refresh(instrument);
                break;
            case ForensicHistoryAction.Analyze:
                StartAnalysis(instrument, user, args.ExpectedSampleId);
                break;
            case ForensicHistoryAction.CompareControl:
                if (args.Entry == view.Selected && Find(instrument.Comp, args.Entry) is { } analysis)
                    CompareControl(instrument, user, analysis);
                break;
        }
    }

    private void OnScan(Entity<ArcaneForensicHistoryComponent> instrument, ref ForensicScannerScanCompletedEvent args)
    {
        if (!CanUse(instrument, args.User) || !CanReach(args.User, args.Target) || TerminatingOrDeleted(args.Subject))
            return;

        var packaged = args.Subject != args.Target;
        var package = packaged ? Clean(Name(args.Target)) : null;
        if (TryComp<ArcaneCollectedSampleComponent>(args.Subject, out var collector))
        {
            var sample = collector.Sample;
            // A sealed bag is a survey target even if the original it encloses is a collected sample.
            if (!packaged && instrument.Comp.AnalyzeSamples)
            {
                CompleteSample(instrument, args.User, collector);
                return;
            }

            var survey = sample.Summary with { Package = package, Analyzed = false };
            Record(instrument, args.User, new ForensicScanEntry(survey, [], [], [], [], _timing.CurTime));
            return;
        }

        TryComp<ForensicsComponent>(args.Subject, out var traces);
        var present = ForensicTraceTypes.None;
        if (traces?.Fingerprints.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
            present |= ForensicTraceTypes.Fingerprints;
        if (traces?.Fibers.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
            present |= ForensicTraceTypes.Fibers;
        if (traces?.DNAs.Count > 0 ||
            _tags.HasTag(args.Subject, ScanSolutions) && _forensics.GetSolutionsDNA(args.Subject).Count > 0)
            present |= ForensicTraceTypes.Dna;
        if (traces?.Residues.Any(p => !string.IsNullOrWhiteSpace(p)) == true ||
            _cleaning.GetActiveTrace(args.Subject) != ForensicCleaningAgent.None)
            present |= ForensicTraceTypes.Residues;

        var summary = new ForensicScanSummary(0, packaged ? ForensicSourceKind.Package : ForensicSourceKind.Object,
            Clean(Identity.Name(args.Subject, EntityManager, args.User)) ?? string.Empty,
            _ticker.RoundDuration(), 0, package, Present: present);
        Record(instrument, args.User, new ForensicScanEntry(summary, [], [], [], [], _timing.CurTime));
    }

    private void CompleteSample(Entity<ArcaneForensicHistoryComponent> instrument, EntityUid user,
        ArcaneCollectedSampleComponent collected)
    {
        collected.Analyzed = true;
        Record(instrument, user, collected.Sample with
        {
            Summary = collected.Sample.Summary with { Analyzed = true },
            MeasuredAt = _timing.CurTime,
        });
    }

    private void OnBloodSampleQuery(Entity<ArcaneCollectedSampleComponent> ent, ref AnalyzedBloodSampleQuery args)
    {
        if (!ent.Comp.Analyzed || ent.Comp.Sample.Summary.Kind != ForensicSourceKind.BloodSwab ||
            TerminatingOrDeleted(ent) || EntityManager.IsQueuedForDeletion(ent))
            return;

        args.Accepted = true;
        args.Traces = ent.Comp.Sample.Dna;
    }

    private void CompareControl(Entity<ArcaneForensicHistoryComponent> instrument, EntityUid user, ForensicScanEntry analysis)
    {
        if (!analysis.Summary.Analyzed || analysis.Fingerprints.Length == 0 ||
            _hands.GetActiveItem(user) is not { } held ||
            !TryComp<ForensicPadComponent>(held, out var pad) || !pad.Used ||
            !HandFingerprint.IsValid(pad.Sample) || pad.Sample.Contains('?'))
        {
            _popup.PopupEntity(Loc.GetString("arcane-forensic-control-needed"), instrument, user);
            return;
        }

        var result = CompareReference(pad.Sample, analysis.Fingerprints);
        var key = result switch
        {
            ReferenceMatch.Exact => "arcane-forensic-control-full",
            ReferenceMatch.CompatibleFragment => "arcane-forensic-control-partial",
            _ => "arcane-forensic-control-none",
        };
        _popup.PopupEntity(Loc.GetString(key), instrument, user);
    }

    public enum ReferenceMatch : byte
    {
        None,
        CompatibleFragment,
        Exact,
    }

    public static ReferenceMatch CompareReference(string reference, IEnumerable<string> fingerprints)
    {
        if (!HandFingerprint.IsValid(reference) || reference.Contains('?'))
            return ReferenceMatch.None;

        var left = HandFingerprint.OrganicCode(reference, "left");
        var right = HandFingerprint.OrganicCode(reference, "right");
        var result = ReferenceMatch.None;
        foreach (var trace in fingerprints)
        {
            if (!HandFingerprint.IsValid(trace) ||
                !(HandFingerprint.Matches(trace, reference) || HandFingerprint.Matches(trace, left) || HandFingerprint.Matches(trace, right)))
                continue;

            if (!trace.Contains('?'))
                return ReferenceMatch.Exact;

            result = ReferenceMatch.CompatibleFragment;
        }

        return result;
    }

    private void OnExamineSample(Entity<ArcaneFieldSampleComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        args.PushText(TryComp<ArcaneCollectedSampleComponent>(ent, out var collected)
            ? ForensicReportText.DescribeSample(collected.Sample.Summary.IdentifySample())
            : Loc.GetString("arcane-forensic-sample-unused"));
    }

    private void OnCollect(Entity<ArcaneFieldSampleComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target)
            return;

        args.DoContactInteraction = false;
        if (HasComp<ArcaneCollectedSampleComponent>(ent) || !CanCollect(ent, args.User, target))
            return;

        args.Handled = _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, ent.Comp.CollectionDelay,
            new ArcaneCollectEvidenceDoAfterEvent(), ent, target: target, used: ent)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private bool CanCollect(EntityUid collector, EntityUid user, EntityUid target)
        => collector != target && _hands.IsHolding(user, collector) && CanReach(user, target) &&
           !HasComp<ArcaneFieldSampleComponent>(target) && !HasComp<Content.Arcane.Shared.EvidenceHandling.ArcaneEvidenceBagComponent>(target);

    private void OnCollected(Entity<ArcaneFieldSampleComponent> ent, ref ArcaneCollectEvidenceDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Args.Target is not { } target || HasComp<ArcaneCollectedSampleComponent>(ent) ||
            !CanCollect(ent, args.Args.User, target))
            return;

        TryComp<ForensicsComponent>(target, out var traces);
        var prints = Array.Empty<string>();
        var fibers = Array.Empty<string>();
        var residues = Array.Empty<string>();
        var dna = Array.Empty<(string Dna, TimeSpan Timestamp)>();
        var truncated = false;
        var cleaner = ForensicCleaningAgent.None;
        switch (ent.Comp.Kind)
        {
            case ForensicSourceKind.FingerprintLift:
                prints = Cap(_fingerprints.GetTraces(target).Select(trace => trace.Pattern), out truncated);
                break;
            case ForensicSourceKind.FiberCollector:
                cleaner = _cleaning.GetActiveTrace(target);
                fibers = Cap(traces?.Fibers ?? [], out var fibersTruncated);
                residues = Cap(traces?.Residues ?? [], out var residuesTruncated,
                    cleaner == ForensicCleaningAgent.None ? PerKindLimit : PerKindLimit - 1);
                truncated = fibersTruncated || residuesTruncated;
                break;
            case ForensicSourceKind.BloodSwab:
                var physical = traces?.DNAs ?? [];
                var solution = _tags.HasTag(target, ScanSolutions) ? _forensics.GetSolutionsDNA(target) : [];
                dna = CapDna(physical.Concat(solution), out truncated);
                break;
        }

        var user = args.Args.User;
        if (prints.Length + fibers.Length + residues.Length + dna.Length == 0 && cleaner == ForensicCleaningAgent.None)
        {
            _popup.PopupEntity(Loc.GetString("arcane-forensic-collection-empty"), target, user);
            return;
        }

        var item = Clean(Identity.Name(target, EntityManager, user)) ?? string.Empty;
        var origin = EnsureComp<ArcaneForensicOriginComponent>(target);
        if (origin.Id == 0)
            origin.Id = ++_lastOrigin;
        var present = ForensicTraceTypes.None;
        if (prints.Length != 0)
            present |= ForensicTraceTypes.Fingerprints;
        if (fibers.Length != 0)
            present |= ForensicTraceTypes.Fibers;
        if (residues.Length != 0 || cleaner != ForensicCleaningAgent.None)
            present |= ForensicTraceTypes.Residues;
        if (dna.Length != 0)
            present |= ForensicTraceTypes.Dna;
        var summary = new ForensicScanSummary(0, ent.Comp.Kind, item, _ticker.RoundDuration(), ++_lastSample, null,
            OriginId: origin.Id, Present: present, Truncated: truncated);
        AddComp<ArcaneCollectedSampleComponent>(ent).Sample = new ForensicScanEntry(summary, prints, fibers, dna, residues, _timing.CurTime, cleaner);
        _meta.SetEntityName(ent, Loc.GetString("arcane-forensic-sample-name",
            ("kind", Loc.GetString(ForensicReportText.SourceKey(summary.Kind))), ("id", summary.SampleId)));
        _popup.PopupEntity(Loc.GetString("arcane-forensic-collection-done", ("id", summary.SampleId)), target, user);
        args.Handled = true;
    }

    private int _lastSample;
    private int _lastOrigin;

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        _analyzing.Clear();
        _lastSample = 0;
        _lastOrigin = 0;
    }

    private void OnMicroscopeInsert(Entity<ArcaneForensicMicroscopeComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == SampleSlot && TryComp<ArcaneForensicHistoryComponent>(ent, out var history))
            Refresh((ent.Owner, history));
    }

    private void OnMicroscopeRemove(Entity<ArcaneForensicMicroscopeComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != SampleSlot)
            return;

        if (ent.Comp.MeasuredSample == args.Entity)
            CancelAnalysis(ent);

        if (TryComp<ArcaneForensicHistoryComponent>(ent, out var history))
            Refresh((ent.Owner, history));
    }

    private void OnMicroscopePower(Entity<ArcaneForensicMicroscopeComponent> ent, ref PowerChangedEvent args)
    {
        if (!args.Powered)
            CancelAnalysis(ent);

        if (TryComp<ArcaneForensicHistoryComponent>(ent, out var history))
            Refresh((ent.Owner, history));
    }

    private void OnMicroscopeAnchor(Entity<ArcaneForensicMicroscopeComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            CancelAnalysis(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // A deleted operator takes their DoAfter with them, without sending a cancellation.
        if (_analyzing.Count > 0)
            _analyzing.RemoveWhere(ReleaseAbandonedAnalysis);
    }

    private bool ReleaseAbandonedAnalysis(EntityUid uid)
    {
        if (!TryComp<ArcaneForensicMicroscopeComponent>(uid, out var microscope))
            return true;
        if (_doAfter.IsRunning(microscope.Operation))
            return false;

        microscope.Operation = null;
        microscope.MeasuredSample = null;
        if (TryComp<ArcaneForensicHistoryComponent>(uid, out var history))
            Refresh((uid, history));
        return true;
    }

    private void CancelAnalysis(Entity<ArcaneForensicMicroscopeComponent> ent)
    {
        var operation = ent.Comp.Operation;
        _analyzing.Remove(ent.Owner);
        ent.Comp.Operation = null;
        ent.Comp.MeasuredSample = null;
        if (_doAfter.IsRunning(operation))
            _doAfter.Cancel(operation);
    }

    private void StartAnalysis(Entity<ArcaneForensicHistoryComponent> ent, EntityUid user, int expectedSampleId)
    {
        if (!TryComp<ArcaneForensicMicroscopeComponent>(ent, out var microscope))
            return;

        if (expectedSampleId <= 0 || !CanAnalyze(ent) ||
            _slots.GetItemOrNull(ent.Owner, SampleSlot) is not { } sample ||
            !TryComp<ArcaneCollectedSampleComponent>(sample, out var collected) ||
            collected.Sample.Summary.SampleId != expectedSampleId)
        {
            Send(ent, user);
            return;
        }

        // Instant actions deliver OnAnalysis inside TryStartDoAfter. Bind the original first,
        // but do not retain an ID for an operation that completed synchronously.
        microscope.MeasuredSample = sample;
        if (!_doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, microscope.AnalyzeDelay,
                new ArcaneAnalyzeEvidenceDoAfterEvent(), ent, target: ent)
            {
                BreakOnMove = true,
                BreakOnDamage = true,
            }, out var operation) || !_doAfter.IsRunning(operation))
        {
            microscope.MeasuredSample = null;
            return;
        }

        microscope.Operation = operation;
        _analyzing.Add(ent.Owner);
        Refresh(ent);
    }

    private void OnAnalysis(Entity<ArcaneForensicMicroscopeComponent> ent, ref ArcaneAnalyzeEvidenceDoAfterEvent args)
    {
        if (ent.Comp.MeasuredSample is not { } measured ||
            ent.Comp.Operation is { } current && current != args.DoAfter.Id)
            return;

        _analyzing.Remove(ent.Owner);
        ent.Comp.Operation = null;
        ent.Comp.MeasuredSample = null;
        if (!TryComp<ArcaneForensicHistoryComponent>(ent, out var history))
            return;

        if (args.Cancelled || args.Handled || !CanUse(ent, args.Args.User) || !_power.IsPowered(ent) ||
            _slots.GetItemOrNull(ent.Owner, SampleSlot) is not { } sample || sample != measured ||
            TerminatingOrDeleted(sample) || EntityManager.IsQueuedForDeletion(sample) ||
            !TryComp<ArcaneCollectedSampleComponent>(sample, out var field))
        {
            Refresh((ent.Owner, history));
            return;
        }

        CompleteSample((ent.Owner, history), args.Args.User, field);
        args.Handled = true;
    }

    private void Record(Entity<ArcaneForensicHistoryComponent> ent, EntityUid user, ForensicScanEntry entry)
    {
        var id = ++ent.Comp.LastEntry;
        // A re-measurement of the same original is not another independent finding.
        if (entry.Summary.Analyzed && entry.Summary.SampleId != 0)
        {
            var previous = ent.Comp.Entries.FindIndex(item => item.Summary.Analyzed &&
                item.Summary.SampleId == entry.Summary.SampleId);
            if (previous != -1)
            {
                id = ent.Comp.Entries[previous].Summary.Id;
                ent.Comp.Entries.RemoveAt(previous);
            }
        }

        ent.Comp.Entries.Insert(0, entry with
        {
            Summary = entry.Summary.SampleId == 0 ? entry.Summary with { Id = id } : entry.Summary with
            {
                Id = id,
                CollectedAt = entry.Summary.Time,
                Time = _ticker.RoundDuration(),
            },
        });
        if (ent.Comp.Entries.Count > Limit)
            ent.Comp.Entries.RemoveAt(Limit);
        ent.Comp.Version++;
        if (ent.Comp.Viewers.TryGetValue(user, out var view))
            view.Selected = id;
        Refresh(ent);
    }

    private static ForensicScanEntry? Find(ArcaneForensicHistoryComponent instrument, int id)
        => instrument.Entries.Find(e => e.Summary.Id == id);

    private void Refresh(Entity<ArcaneForensicHistoryComponent> ent)
    {
        var lookupContext = new ForensicFingerprintLookupContext();
        foreach (var actor in ent.Comp.Viewers.Keys.ToArray())
            Send(ent, actor, lookupContext: lookupContext);
    }

    private void Send(Entity<ArcaneForensicHistoryComponent> ent, EntityUid actor, int selectionRequest = 0,
        ForensicFingerprintLookupContext? lookupContext = null)
    {
        if (!CanUse(ent, actor))
        {
            if (HasComp<ArcaneForensicMicroscopeComponent>(ent))
                _ui.CloseUi(ent.Owner, Key, actor);
            return;
        }

        if (!_ui.IsUiOpen(ent.Owner, Key, actor) ||
            !ent.Comp.Viewers.TryGetValue(actor, out var view))
            return;

        var selected = Find(ent.Comp, view.Selected) ?? (ent.Comp.Entries.Count > 0 ? ent.Comp.Entries[0] : null);
        view.Selected = selected?.Summary.Id ?? 0;
        _ui.ServerSendUiMessage(ent.Owner, Key, new ForensicHistoryView(ent.Comp.Version,
            ent.Comp.Entries.Select(e => e.Summary).ToArray(),
            selected == null ? null : ToDetail(ent, selected, actor, includeFullLookup: true, lookupContext),
            HasComp<ArcaneForensicMicroscopeComponent>(ent), CanAnalyze(ent), ent.Comp.AnalyzeSamples, GetTrayView(ent),
            selectionRequest), actor);
    }

    private ForensicTrayView? GetTrayView(EntityUid instrument)
    {
        if (!TryComp<ArcaneForensicMicroscopeComponent>(instrument, out var microscope))
            return null;

        ForensicSourceKind? kind = null;
        var id = 0;
        if (_slots.GetItemOrNull(instrument, SampleSlot) is { } sample)
        {
            if (TryComp<ArcaneFieldSampleComponent>(sample, out var collector))
                kind = collector.Kind;
            if (TryComp<ArcaneCollectedSampleComponent>(sample, out var collected))
                id = collected.Sample.Summary.SampleId;
        }

        return new ForensicTrayView(_power.IsPowered(instrument), microscope.Analyzing, kind, id);
    }

    private ForensicHistoryDetail ToDetail(EntityUid instrument, ForensicScanEntry scan, EntityUid actor,
        bool includeFullLookup = true, ForensicFingerprintLookupContext? lookupContext = null)
    {
        if (!scan.Summary.Analyzed)
            return new ForensicHistoryDetail(scan.Summary, [], [], [], []);

        lookupContext ??= new ForensicFingerprintLookupContext();
        var prints = new ForensicFingerprintView[scan.Fingerprints.Length];
        for (var i = 0; i < scan.Fingerprints.Length; i++)
        {
            var pattern = scan.Fingerprints[i];
            var partial = pattern.Contains('?');
            if (!partial && !includeFullLookup)
            {
                prints[i] = new ForensicFingerprintView(pattern, false, ForensicFingerprintLookup.Unavailable, []);
                continue;
            }

            var candidates = Cap(_fingerprints.FindCandidates(actor, instrument, pattern, lookupContext, out var lookup), out _);
            prints[i] = new ForensicFingerprintView(pattern, partial, lookup, candidates);
        }

        var dna = scan.Dna.Select(trace => new ForensicDnaView(trace.Dna,
            trace.Timestamp > TimeSpan.Zero && trace.Timestamp <= scan.MeasuredAt
                ? scan.MeasuredAt - trace.Timestamp
                : null)).ToArray();
        return new ForensicHistoryDetail(scan.Summary, prints, scan.Fibers, dna, scan.Residues, scan.Cleaner);
    }

    private void Print(Entity<ArcaneForensicHistoryComponent> ent, EntityUid user, ForensicScanEntry scan)
    {
        if (!scan.Summary.Analyzed)
        {
            _popup.PopupEntity(Loc.GetString("arcane-forensic-survey-not-printable"), ent, user);
            return;
        }

        if (_timing.CurTime < ent.Comp.PrintReadyAt)
        {
            _popup.PopupEntity(Loc.GetString("forensic-scanner-printer-not-ready"), ent, user);
            return;
        }

        if (HasComp<ArcaneForensicMicroscopeComponent>(ent) && !_power.IsPowered(ent))
            return;

        ent.Comp.PrintReadyAt = _timing.CurTime + ent.Comp.PrintCooldown;
        var report = SpawnAtPosition(ent.Comp.ReportPrototype, Transform(ent).Coordinates);
        _meta.SetEntityName(report, Loc.GetString("forensic-scanner-report-title", ("entity", scan.Summary.Subject)));
        _paper.SetContent(report, FormatReport(ToDetail(ent, scan, user, includeFullLookup: false)));
        _hands.PickupOrDrop(user, report, checkActionBlocker: false);
        _audio.PlayPvs(PrintSound, ent);
    }

    private string FormatReport(ForensicHistoryDetail detail)
    {
        var scan = detail.Summary;
        var text = new StringBuilder();
        text.Append("[bold]").Append(FormattedMessage.EscapeText(scan.Subject)).AppendLine("[/bold]");
        text.AppendLine(Loc.GetString("forensic-scanner-interface-scan-time", ("time", ForensicReportText.RoundTime(scan.Time))));
        text.AppendLine(Loc.GetString(ForensicReportText.SourceKey(scan.Kind)));
        if (scan.SampleId != 0)
            text.AppendLine(Loc.GetString("arcane-forensic-sample-id", ("id", scan.SampleId)));
        if (scan.OriginId != 0)
            text.AppendLine(Loc.GetString("arcane-forensic-origin-id", ("id", scan.OriginId)));
        if (scan.CollectedAt is { } collected)
            text.AppendLine(Loc.GetString("arcane-forensic-collected-at", ("time", ForensicReportText.RoundTime(collected))));
        if (scan.Package is { } package)
            text.AppendLine(Loc.GetString("arcane-forensic-in-package", ("package", FormattedMessage.EscapeText(package))));

        if (scan.Truncated)
            text.AppendLine(Loc.GetString("arcane-forensic-traces-truncated"));

        Section(text, "forensic-scanner-interface-fingerprints", detail.Fingerprints.Select(trace => ForensicReportText.FormatFingerprint(trace, includeFullLookup: false)));
        Section(text, "forensic-scanner-interface-fibers", detail.Fibers);
        Section(text, "arcane-forensic-blood-dna", detail.Dna.Select(ForensicReportText.FormatDna));
        var residues = ForensicReportText.ResidueLines(detail);
        Section(text, "forensic-scanner-interface-residues", residues);
        if (detail.Fingerprints.Length + detail.Fibers.Length + detail.Dna.Length + residues.Length == 0)
            text.AppendLine(Loc.GetString("arcane-forensic-no-traces"));

        return text.ToString();
    }

    private void Section(StringBuilder report, string header, IEnumerable<string> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (first)
            {
                report.AppendLine().Append("[bold]").Append(Loc.GetString(header)).AppendLine("[/bold]");
                first = false;
            }
            report.AppendLine(FormattedMessage.EscapeText(value));
        }
    }

    private static string? Clean(string? value)
        => value == null ? null : new string(value.Where(c => !char.IsControl(c)).Take(ValueLimit).ToArray());

    private static string[] Cap(IEnumerable<string> values, out bool truncated, int limit = PerKindLimit)
    {
        var entries = values.Select(x => Clean(x) ?? string.Empty)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(limit + 1).ToArray();
        truncated = entries.Length > limit;
        return truncated ? entries[..limit] : entries;
    }

    private static (string Dna, TimeSpan Timestamp)[] CapDna(IEnumerable<(string Dna, TimeSpan Timestamp)> values,
        out bool truncated)
    {
        var entries = values.Select(trace => (Dna: Clean(trace.Dna) ?? string.Empty, trace.Timestamp))
            .Where(trace => trace.Dna.Length != 0)
            .GroupBy(trace => trace.Dna)
            .Take(PerKindLimit + 1)
            .Select(group => group.MaxBy(trace => trace.Timestamp))
            .ToArray();
        truncated = entries.Length > PerKindLimit;
        return truncated ? entries[..PerKindLimit] : entries;
    }
}
