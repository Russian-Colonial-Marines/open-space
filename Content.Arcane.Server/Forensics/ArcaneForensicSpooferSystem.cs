using Content.Arcane.Shared.EvidenceHandling;
using Content.Arcane.Shared.Forensics;
using Content.Server.Administration.Logs;
using Content.Shared.ActionBlocker;
using Content.Shared.Database;
using Content.Shared.Forensics.Components;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs.Components;
using Content.Shared.Popups;
using Content.Shared.Timing.Systems;
using Content.Shared.Verbs;

namespace Content.Arcane.Server.Forensics;

[RegisterComponent]
public sealed partial class ArcaneForensicSpooferComponent : Component
{
    internal readonly List<ImitationTrace> Samples = [];
    internal readonly Dictionary<int, string> Notes = [];
    internal ImitationTrace? Selected;
    internal int LastSampleId;
    internal bool Applying;
}

internal readonly record struct ImitationTrace(string Pattern, bool Fiber, int Id = 0);

/// <summary>
/// In-game counterplay. This device copies only traces already present in the simulation.
/// </summary>
public sealed partial class ArcaneForensicSpooferSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private ArcaneForensicFingerprintSystem _fingerprints = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private UseDelaySystem _delay = default!;

    public const int LimitPerType = ForensicSpooferState.LimitPerType;
    private const int SurfaceLimit = 32;
    private const string TraceDelay = "forensic-trace";
    private const int MaxTraceLength = 128;
    private const ForensicSpooferUiKey Key = ForensicSpooferUiKey.Key;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ArcaneForensicSpooferComponent, AfterInteractEvent>(OnInteract);
        SubscribeLocalEvent<ArcaneForensicSpooferComponent, UseInHandEvent>(OnUse);
        SubscribeLocalEvent<ArcaneForensicSpooferComponent, GetVerbsEvent<AlternativeVerb>>(OnVerbs);
        SubscribeLocalEvent<ArcaneForensicSpooferComponent, BoundUIOpenedEvent>(OnOpen);
        Subs.BuiEvents<ArcaneForensicSpooferComponent>(Key, s => s.Event<ForensicSpooferCommand>(OnCommand));
        SubscribeLocalEvent<BoundUserInterfaceCheckRangeEvent>(OnUiRange);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private bool Controlled(EntityUid device, EntityUid user)
        => !TerminatingOrDeleted(device) && !EntityManager.IsQueuedForDeletion(device) &&
           _hands.IsHolding(user, device) && _blocker.CanInteract(user, device);

    private bool ValidTarget(EntityUid device, EntityUid user, EntityUid target)
        => device != target && target != user && !TerminatingOrDeleted(target) &&
           !EntityManager.IsQueuedForDeletion(target) && !HasComp<MobStateComponent>(target) &&
           !HasComp<ArcaneEvidenceBagComponent>(target) && !HasComp<ArcaneFieldSampleComponent>(target) &&
           _blocker.CanInteract(user, target) && _interaction.IsAccessible(user, target) &&
           _interaction.InRangeUnobstructed(user, target);

    private void OnUse(Entity<ArcaneForensicSpooferComponent> device, ref UseInHandEvent args)
    {
        if (args.Handled || !Controlled(device, args.User))
            return;

        args.Handled = _ui.TryOpenUi(device.Owner, Key, args.User);
    }

    private void OnUiRange(ref BoundUserInterfaceCheckRangeEvent args)
    {
        if (args.UiKey.Equals(Key) && !Controlled(args.Target, args.Actor))
            args.Result = BoundUserInterfaceRangeResult.Fail;
    }

    private void OnOpen(Entity<ArcaneForensicSpooferComponent> device, ref BoundUIOpenedEvent args)
    {
        if (!args.UiKey.Equals(Key))
            return;

        if (!Controlled(device, args.Actor))
        {
            _ui.CloseUi(device.Owner, Key, args.Actor);
            return;
        }

        Refresh(device);
    }

    private void OnCommand(Entity<ArcaneForensicSpooferComponent> device, ref ForensicSpooferCommand args)
    {
        if (!Controlled(device, args.Actor))
            return;

        var slotId = args.Slot;
        var index = slotId > 0 ? device.Comp.Samples.FindIndex(sample => sample.Id == slotId) : -1;
        switch (args.Action)
        {
            case ForensicSpooferAction.Read when device.Comp.Applying:
                device.Comp.Applying = false;
                break;
            case ForensicSpooferAction.Apply when !device.Comp.Applying:
                device.Comp.Applying = true;
                break;
            case ForensicSpooferAction.Select when index >= 0 && index < device.Comp.Samples.Count:
                if (device.Comp.Selected == device.Comp.Samples[index])
                    return;
                device.Comp.Selected = device.Comp.Samples[index];
                break;
            case ForensicSpooferAction.Rename when index >= 0 && index < device.Comp.Samples.Count:
                if (args.Note is not { Length: <= ForensicSpooferCommand.MaxNoteLength } note)
                    return;
                foreach (var character in note)
                {
                    if (char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format)
                        return;
                }

                note = note.Trim();
                if (note.Length == 0)
                {
                    if (!device.Comp.Notes.Remove(args.Slot))
                        return;
                }
                else
                {
                    if (device.Comp.Notes.GetValueOrDefault(args.Slot) == note)
                        return;
                    device.Comp.Notes[args.Slot] = note;
                }
                break;
            case ForensicSpooferAction.Delete when index >= 0:
                if (device.Comp.Selected == device.Comp.Samples[index])
                {
                    device.Comp.Selected = null;
                    device.Comp.Applying = false;
                }

                device.Comp.Samples.RemoveAt(index);
                device.Comp.Notes.Remove(args.Slot);
                break;
            default:
                return;
        }

        Refresh(device);
    }

    private void Refresh(Entity<ArcaneForensicSpooferComponent> device)
    {
        var comp = device.Comp;
        var slots = new ForensicSpooferSlot[comp.Samples.Count];
        for (var index = 0; index < slots.Length; index++)
        {
            var sample = comp.Samples[index];
            slots[index] = new ForensicSpooferSlot(sample.Id, index + 1, sample.Fiber,
                comp.Notes.GetValueOrDefault(sample.Id));
        }

        var selected = comp.Selected?.Id ?? 0;
        _ui.SetUiState(device.Owner, Key, new ForensicSpooferState(comp.Applying, selected, slots));
    }

    private void OnVerbs(Entity<ArcaneForensicSpooferComponent> device, ref GetVerbsEvent<AlternativeVerb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !Controlled(device, user))
            return;

        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(device.Comp.Applying ? "arcane-forensic-spoof-read" : "arcane-forensic-spoof-apply"),
            Act = () => Toggle(device, user),
            DoContactInteraction = false,
        });

        for (var index = 0; index < device.Comp.Samples.Count; index++)
        {
            var sample = device.Comp.Samples[index];
            args.Verbs.Add(new AlternativeVerb
            {
                Category = VerbCategory.SelectType,
                Text = Loc.GetString(sample.Fiber ? "arcane-forensic-spoof-fiber" : "arcane-forensic-spoof-print",
                    ("slot", index + 1)),
                Act = () =>
                {
                    if (!Controlled(device, user) || !device.Comp.Samples.Contains(sample))
                        return;

                    device.Comp.Selected = sample;
                    device.Comp.Applying = true;
                    Refresh(device);
                    _popup.PopupEntity(Loc.GetString("arcane-forensic-spoof-apply"), device, user);
                },
                DoContactInteraction = false,
            });
        }
    }

    private void Toggle(Entity<ArcaneForensicSpooferComponent> device, EntityUid user)
    {
        if (!Controlled(device, user))
            return;

        device.Comp.Applying = !device.Comp.Applying;
        Refresh(device);
        _popup.PopupEntity(Loc.GetString(device.Comp.Applying ? "arcane-forensic-spoof-apply" : "arcane-forensic-spoof-read"),
            device, user);
    }

    private void OnInteract(Entity<ArcaneForensicSpooferComponent> device, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            !Controlled(device, args.User) || !ValidTarget(device, args.User, target) ||
            !_delay.TryResetDelay(device.Owner, checkDelayed: true, id: TraceDelay))
            return;

        args.DoContactInteraction = false;
        args.Handled = true;
        if (device.Comp.Applying)
        {
            if (device.Comp.Selected is not { } trace || !device.Comp.Samples.Contains(trace) || !Apply(target, trace))
            {
                _popup.PopupEntity(Loc.GetString("arcane-forensic-spoof-no-change"), target, args.User);
                return;
            }

            _logs.Add(LogType.Action, LogImpact.Medium,
                $"{ToPrettyString(args.User):user} applied a stored forensic trace from {ToPrettyString(device):tool} to {ToPrettyString(target):target}");
            _popup.PopupEntity(Loc.GetString("arcane-forensic-spoof-applied"), target, args.User);
            return;
        }

        var added = 0;
        var printsFull = false;
        var fibersFull = false;
        foreach (var trace in _fingerprints.GetTraces(target))
            if (AddSample(device.Comp, new ImitationTrace(trace.Pattern, false), ref printsFull))
                added++;
        if (TryComp<ForensicsComponent>(target, out var traces))
        {
            foreach (var fiber in traces.Fibers)
                if (AddSample(device.Comp, new ImitationTrace(fiber, true), ref fibersFull))
                    added++;
        }

        if (added > 0)
        {
            Refresh(device);
            _logs.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.User):user} copied forensic traces from {ToPrettyString(target):target} to {ToPrettyString(device):tool}");
        }

        var feedback = (printsFull, fibersFull) switch
        {
            (true, true) => "arcane-forensic-spoof-full-both",
            (true, false) => "arcane-forensic-spoof-full-prints",
            (false, true) => "arcane-forensic-spoof-full-fibers",
            _ when added > 0 => "arcane-forensic-spoof-read-result",
            _ => "arcane-forensic-spoof-no-new",
        };
        _popup.PopupEntity(Loc.GetString(feedback, ("count", added), ("limit", LimitPerType)), target, args.User);
    }

    private static bool AddSample(ArcaneForensicSpooferComponent device, ImitationTrace trace, ref bool full)
    {
        if (trace.Pattern.Length == 0 || trace.Pattern.Length > MaxTraceLength ||
            device.Samples.Exists(sample => sample.Pattern == trace.Pattern && sample.Fiber == trace.Fiber))
            return false;

        var count = 0;
        foreach (var sample in device.Samples)
            if (sample.Fiber == trace.Fiber)
                count++;
        if (count >= LimitPerType)
        {
            full = true;
            return false;
        }

        var stored = trace with { Id = ++device.LastSampleId };
        device.Samples.Add(stored);
        device.Selected ??= stored;
        return true;
    }

    private bool Apply(EntityUid target, ImitationTrace trace)
    {
        if (!trace.Fiber)
            return _fingerprints.TryApplyTrace(target, trace.Pattern);

        var forensics = EnsureComp<ForensicsComponent>(target);
        if (forensics.Fibers.Count >= SurfaceLimit || !forensics.Fibers.Add(trace.Pattern))
            return false;

        Dirty(target, forensics);
        return true;
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        var query = EntityQueryEnumerator<ArcaneForensicSpooferComponent>();
        while (query.MoveNext(out var uid, out var tool))
        {
            tool.Samples.Clear();
            tool.Notes.Clear();
            tool.Selected = null;
            tool.Applying = false;
            Refresh((uid, tool));
        }
    }
}
