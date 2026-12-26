using System.Globalization;
using System.Linq;
using Content.Medical.Shared.Surgery.Effects.Step;
using Content.Medical.Common.Traumas;
using Content.Arcane.Shared.Surgery;
using Content.Client._Arcane.Medical;
using Content.Client.UserInterface.Controls;
using Content.Medical.Common.Body;
using Content.Medical.Common.Surgery;
using Content.Medical.Common.Surgery.Tools;
using Content.Medical.Common.Targeting;
using Content.Medical.Common.Wounds;
using Content.Medical.Shared.Body;
using Content.Medical.Shared.Surgery;
using Content.Medical.Shared.Surgery.Conditions;
using Content.Medical.Shared.Surgery.Steps;
using Content.Medical.Shared.Surgery.Steps.Parts;
using Content.Medical.Shared.Targeting;
using Content.Medical.Shared.Wounds;
using Content.Shared.ActionBlocker;
using Content.Shared.Body;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Robust.Client.Player;
using Robust.Shared.Profiling;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Surgery;

/// <summary>
/// Patient chart adapted from Arcane #483/#499/#570/#599. The window displays
/// replicated anatomy; step execution is still owned and validated by SurgerySystem.
/// </summary>
[GenerateTypedNameReferences]
public sealed partial class SurgeryChartWindow : FancyWindow
{
    // Some anatomy and tool states change without a UI message. Sample those states
    // at a stable rate instead of running all surgery conditions on every render frame.
    private const float RefreshInterval = 0.125f;
    private static readonly Color ChartBackground = MedicalChartPalette.Background;
    internal static readonly Color ChartAccent = MedicalChartPalette.Accent;
    internal static readonly Color ChartMuted = MedicalChartPalette.Muted;
    private static readonly TimeSpan TargetSyncTimeout = TimeSpan.FromSeconds(1);

    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ILocalizationManager _loc = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ProfManager _prof = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly BodySystem _body;
    private readonly BodyPartSystem _bodyPart;
    private readonly DamageableSystem _damage;
    private readonly SurgerySystem _surgery;
    private readonly RoboticSurgerySystem _robotic;
    private readonly SpriteSystem _sprites;
    private readonly ActionBlockerSystem _actionBlocker;

    private EntityUid _patient;
    private ChartPart? _part;
    private EntProtoId? _expanded;
    private TargetBodyPart? _lastTarget;
    private (TargetBodyPart Target, TimeSpan Until)? _pendingTarget;
    private bool _nativeTargetUnavailable;
    private float _refreshElapsed;

    private readonly Dictionary<TargetBodyPart, ChartPart> _dollParts = new();
    private readonly List<EntityUid> _otherParts = new();
    private readonly List<EntityUid> _shownOtherParts = new();
    private readonly Dictionary<EntityUid, PartStatus> _partStatus = new();
    private readonly Dictionary<(TargetBodyPart, string), Texture> _textures = new();
    private readonly Dictionary<(EntityUid Step, bool Robotic),
        (IReadOnlyList<(LocId Key, BaseSurgeryToolComponent Fallback)> Tools, Texture? Icon)> _stepPresentation = new();
    private readonly List<(EntProtoId Id, Entity<SurgeryComponent> Surgery)> _eligible = new();
    private readonly List<(EntProtoId Id, Entity<SurgeryComponent> Surgery)> _chain = new();
    private readonly HashSet<EntProtoId> _visited = new();
    private readonly HashSet<EntProtoId> _requirements = new();
    private readonly Dictionary<(EntityUid Surgery, EntProtoId Step), bool> _stepChecks = new();
    private readonly List<SurgeryChartOperation> _entries = new();
    private readonly List<SurgeryChartStep> _steps = new();
    private readonly List<SurgeryChartRow> _rows = new();
    private readonly List<(EntProtoId, ChartGroup)> _layout = new();
    private readonly Dictionary<EntityUid, ChartGroup> _purposes = new();
    private readonly Dictionary<EntityUid, LocId?> _indications = new();
    private readonly HashSet<ChartGroup> _openGroups = new() { ChartGroup.Indicated };
    private readonly List<(ChartGroup Group, MedicalChartButton Button)> _groupButtons = new();
    private CultureInfo? _shownSectionCulture;
    private (ChartPart, PartStatus)? _shownPart;
    private CultureInfo? _shownPartCulture;
    private CultureInfo? _shownStaticCulture;
    private bool? _shownDamageOnly;

    public event Action<EntityUid?, EntProtoId?, EntProtoId?>? OnPlanChanged;
    public event Action<ArcaneSurgeryClearPlanBuiMsg>? OnPlanClearRequested;

    public SurgeryChartWindow()
    {
        // Style only this instance; other FancyWindow users keep their current theme.
        foreach (var child in Children)
        {
            if (child is PanelContainer background && child.HasStyleClass("BackgroundPanel"))
            {
                background.ModulateSelfOverride = Color.White;
                background.PanelOverride = new StyleBoxFlat(ChartBackground);
            }
        }
        FindControl<PanelContainer>("WindowHeader").PanelOverride = new StyleBoxFlat(ChartBackground);
        FindControl<Label>("WindowTitle").FontColorOverride = ChartAccent;
        FindControl<TextureButton>("CloseButton").ModulateSelfOverride = ChartMuted;
        RobustXamlLoader.Load(this);
        IoCManager.InjectDependencies(this);
        _body = _entities.System<BodySystem>();
        _bodyPart = _entities.System<BodyPartSystem>();
        _damage = _entities.System<DamageableSystem>();
        _surgery = _entities.System<SurgerySystem>();
        _robotic = _entities.System<RoboticSurgerySystem>();
        _sprites = _entities.System<SpriteSystem>();
        _actionBlocker = _entities.System<ActionBlockerSystem>();
        PartStatusCard.PanelOverride = new StyleBoxFlat(MedicalChartPalette.Panel)
        {
            BorderColor = MedicalChartPalette.Divider,
            BorderThickness = new Thickness(1),
        };
        Doll.OnPartPressed += SelectDollPart;
    }

    public void SetPatient(EntityUid patient)
    {
        _patient = patient;
        Refresh();
    }

    public void SelectDollPart(TargetBodyPart target)
    {
        if (target == TargetBodyPart.Groin)
            target = TargetBodyPart.Chest;
        if (!_dollParts.TryGetValue(target, out var part))
            return;

        _pendingTarget = null;
        if (_player.LocalEntity is { } surgeon &&
            _entities.TryGetComponent<TargetingComponent>(surgeon, out var targeting) && targeting.Target != target)
        {
            _pendingTarget = (target, _timing.CurTime + TargetSyncTimeout);
            if (part.MissingSlot != null)
            {
                // A vacant slot can be targeted before it has an entity to put in the plan.
                _entities.EntityNetManager.SendSystemNetworkMessage(new ChangeTargetMessage(target));
            }
        }

        SelectPart(part);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        _refreshElapsed += args.DeltaSeconds;
        if (_refreshElapsed >= RefreshInterval)
            Refresh();
    }

    private void Refresh()
    {
        _refreshElapsed = 0;
        UpdateStaticLabels();
        if (_entities.Deleted(_patient) ||
            _player.LocalEntity is not { } user || _entities.Deleted(user))
        {
            NoTreatableWounds.Visible = false;
            UpdateWindowTitle(null);
            return;
        }

        using var sample = _prof.Group("Surgery chart refresh");

        CollectParts();
        FollowTarget(user);
        if (!_nativeTargetUnavailable && !IsPresent(_part))
        {
            _expanded = null;
            _part = _dollParts.TryGetValue(TargetBodyPart.Chest, out var torso)
                ? torso
                : _otherParts.Count > 0 ? new ChartPart(_otherParts[0], null, null) : null;
        }

        Doll.Selected = _part?.Target;
        UpdateOtherParts();
        UpdatePartStatus();

        var warning = GetInteractionWarning(user);
        Warning.Visible = warning != null && _part != null;
        Warning.Text = warning ?? string.Empty;
        UpdateOperations(user, warning);
        UpdateWindowTitle(_part);
    }

    private void UpdateWindowTitle(ChartPart? selection)
    {
        if (selection is not { } part)
        {
            var genericTitle = Loc.GetString("arcane-surgery-chart-title");
            if (Title != genericTitle)
                Title = genericTitle;
            return;
        }

        var partName = _shownPart?.Item2.Name ?? GetPartStatus(part).Name;
        var title = _expanded is { } id
            ? Loc.GetString("arcane-surgery-chart-operation-title",
                ("part", partName), ("operation", _entries.Find(entry => entry.Id == id).Name ?? string.Empty))
            : Loc.GetString("arcane-surgery-chart-part-title", ("part", partName));
        if (Title != title)
            Title = title;
    }

    private void UpdateStaticLabels()
    {
        var culture = _loc.DefaultCulture;
        if (_shownStaticCulture == culture)
            return;

        _shownStaticCulture = culture;
        IntegrityLabel.Text = Loc.GetString("arcane-surgery-chart-integrity-label");
        BleedingLabel.Text = Loc.GetString("arcane-surgery-chart-bleeding-label");
        PartStatesLabel.Text = Loc.GetString("arcane-surgery-chart-part-states");
        ToolsHint.Text = Loc.GetString("arcane-surgery-chart-tools-hint");
        _shownDamageOnly = null;
    }

    private void FollowTarget(EntityUid user)
    {
        if (!_entities.TryGetComponent<TargetingComponent>(user, out var targeting))
            return;

        var target = targeting.Target;
        if (_pendingTarget is { } pending)
        {
            if (target != pending.Target && _timing.CurTime < pending.Until)
                return;

            _pendingTarget = null;
        }
        else if (target == _lastTarget && IsPresent(_part))
            return;

        var hadTarget = _lastTarget != null;
        _lastTarget = target;
        var chartTarget = target == TargetBodyPart.Groin ? TargetBodyPart.Chest : target;
        if (!_dollParts.TryGetValue(chartTarget, out var part))
        {
            // A chart may suggest a fallback on first open, but never replace a later HUD
            // choice with a different anatomical target. Vacant real slots are in _dollParts.
            if (!hadTarget || _nativeTargetUnavailable)
                return;

            _nativeTargetUnavailable = true;
            _part = null;
            _expanded = null;
            InvalidateTargetPlan(user, target);
            return;
        }

        _nativeTargetUnavailable = false;
        if (_part != part)
        {
            _part = part;
            if (GetConfirmedPlan(user, part) is { } plan)
                _expanded = plan.Surgery;
            else
            {
                _expanded = null;
                InvalidateTargetPlan(user, target);
            }
        }
    }

    private void InvalidateTargetPlan(EntityUid user, TargetBodyPart target)
    {
        if (_entities.TryGetComponent<ArcaneSurgeryPlanComponent>(user, out var plan) && plan.Patient == _patient)
            OnPlanClearRequested?.Invoke(new ArcaneSurgeryClearPlanBuiMsg(
                _entities.GetNetEntity(plan.Part), plan.Surgery, plan.Step, target));
    }

    private ArcaneSurgeryPlanComponent? GetConfirmedPlan(EntityUid surgeon, ChartPart part)
    {
        if (!_entities.TryGetComponent<ArcaneSurgeryPlanComponent>(surgeon, out var plan) ||
            plan.Patient != _patient || plan.Part != part.Entity)
            return null;

        ProtoId<OrganCategoryPrototype>? slot = null;
        if (plan.Surgery is { } surgery && _surgery.GetSingleton(surgery) is { } singleton &&
            _entities.TryGetComponent<SurgeryPartRemovedConditionComponent>(singleton, out var removal))
            slot = removal.Category;

        return slot == part.MissingSlot ? plan : null;
    }

    private bool IsPresent(ChartPart? part)
    {
        if (part is not { } selected)
            return false;

        return selected.Target is { } target
            ? _dollParts.TryGetValue(target, out var found) && found == selected
            : _otherParts.Contains(selected.Entity);
    }

    private void SelectPart(ChartPart part)
    {
        _nativeTargetUnavailable = false;
        if (_part == part && _player.LocalEntity is { } user &&
            GetConfirmedPlan(user, part) is { } plan && plan.Surgery == _expanded)
        {
            if (part.MissingSlot == null && _pendingTarget is { } pending)
                _entities.EntityNetManager.SendSystemNetworkMessage(new ChangeTargetMessage(pending.Target));
            return;
        }

        if (_part != part)
            _expanded = null;
        _part = part;
        SendPlan(part, _expanded);
        Refresh();
    }

    private void SendPlan(ChartPart part, EntProtoId? surgery, EntProtoId? step = null)
    {
        // A vacant slot uses its parent only for a specifically chosen reattachment.
        OnPlanChanged?.Invoke(part.MissingSlot == null || surgery != null ? part.Entity : null, surgery, step);
    }

    private void CollectParts()
    {
        _dollParts.Clear();
        _otherParts.Clear();
        _partStatus.Clear();

        foreach (var organ in _body.GetExternalOrgans(_patient))
        {
            if (!_entities.TryGetComponent<BodyPartComponent>(organ, out var bodyPart) ||
                _body.GetBody(organ) != _patient || _entities.HasComponent<OrganReattachedComponent>(organ))
                continue;

            var target = _body.GetTargetBodyPart(bodyPart.PartType, bodyPart.Symmetry);
            var status = GetPartStatus(organ);
            _partStatus[organ] = status;
            if ((target == TargetBodyPart.Chest && bodyPart.PartType != BodyPartType.Torso) ||
                !_dollParts.TryAdd(target, new ChartPart(organ, target, null)))
                _otherParts.Add(organ);
        }

        // A part inserted but not yet sealed still takes surgery on its parent's slot.
        // List only vacant or pending external slots that actually exist on this patient.
        foreach (var organ in _partStatus.Keys)
        {
            var bodyPart = _entities.GetComponent<BodyPartComponent>(organ);
            foreach (var (target, category, _) in SurgeryChartDoll.Slots)
            {
                var slot = new ProtoId<OrganCategoryPrototype>(category);
                if (_dollParts.ContainsKey(target) || !bodyPart.Slots.Contains(slot) ||
                    _body.GetOrgan(_patient, slot) is { } child && !_entities.HasComponent<OrganReattachedComponent>(child))
                    continue;

                _dollParts.Add(target, new ChartPart(organ, target, slot));
            }
        }

        foreach (var (target, category, _) in SurgeryChartDoll.Slots)
        {
            if (!_dollParts.TryGetValue(target, out var part))
            {
                Doll.SetCell(target, null);
                continue;
            }

            var status = GetPartStatus(part);
            var severity = ((int) status.Severity).ToString();
            Doll.SetCell(target, new SurgeryChartDoll.Cell(
                GetTexture(target, category, severity),
                status.Bleeding ? GetTexture(target, category, "bleed") : null,
                status.Opened != OpenFlags.None,
                part.MissingSlot != null,
                status.Name));
        }
    }

    private void UpdateOtherParts()
    {
        var changed = _shownOtherParts.Count != _otherParts.Count;
        for (var i = 0; i < _otherParts.Count && !changed; i++)
            changed = _shownOtherParts[i] != _otherParts[i];

        if (changed)
        {
            OtherParts.DisposeAllChildren();
            _shownOtherParts.Clear();
            foreach (var part in _otherParts)
            {
                _shownOtherParts.Add(part);
                var button = new Button { Text = Name(part), ToggleMode = true };
                button.OnPressed += _ => SelectPart(new ChartPart(part, null, null));
                OtherParts.AddChild(button);
            }
        }

        for (var i = 0; i < _shownOtherParts.Count; i++)
        {
            if (OtherParts.GetChild(i) is Button button)
                button.Pressed = _part?.Entity == _shownOtherParts[i] && _part.Value.MissingSlot == null;
        }
    }

    private void UpdatePartStatus()
    {
        var next = _part is { } selection ? (selection, GetPartStatus(selection)) : ((ChartPart, PartStatus)?) null;
        var culture = _loc.DefaultCulture;
        if (_shownPart == next && _shownPartCulture == culture)
            return;

        _shownPart = next;
        _shownPartCulture = culture;
        PartStates.DisposeAllChildren();
        PartInfo.Visible = next != null;
        PartStatesView.Visible = next != null;
        if (next is not { } data)
        {
            PartName.Text = Loc.GetString("arcane-surgery-chart-no-part");
            PartName.ToolTip = null;
            PartSeverity.Text = string.Empty;
            PartBleeding.Text = string.Empty;
            return;
        }

        var status = data.Item2;
        PartName.Text = status.Name;
        PartName.ToolTip = status.Name;
        PartSeverity.Text = Loc.GetString($"arcane-surgery-chart-severity-{status.Severity.ToString().ToLowerInvariant()}");
        PartBleeding.Text = Loc.GetString(status.Bleeding ? "arcane-surgery-chart-bleeding" : "arcane-surgery-chart-not-bleeding");
        var healthy = Color.FromHex("#79CC96");
        PartSeverity.FontColorOverride = status.Severity == WoundableSeverity.Healthy ? healthy : Color.FromHex("#E0A93F");
        PartBleeding.FontColorOverride = status.Bleeding ? Color.FromHex("#E27970") : healthy;
        if (status.Opened == OpenFlags.None)
            AddState("arcane-surgery-chart-state-none", ChartMuted);

        if (status.Opened.HasFlag(OpenFlags.Incision))
            AddState("arcane-surgery-chart-incision-open");
        if (status.Opened.HasFlag(OpenFlags.Retracted))
            AddState("arcane-surgery-chart-retracted");
        if (status.Opened.HasFlag(OpenFlags.Clamped))
            AddState("arcane-surgery-chart-clamped");
        if (status.Opened.HasFlag(OpenFlags.Sawed))
            AddState("arcane-surgery-chart-bones-sawed");
        if (status.Opened.HasFlag(OpenFlags.Cavity))
            AddState("arcane-surgery-chart-cavity-open");
    }

    private void AddState(LocId key, Color? color = null)
    {
        PartStates.AddChild(new Label { Text = "• " + Loc.GetString(key), FontColorOverride = color ?? Color.FromHex("#E0A93F") });
    }

    private PartStatus GetPartStatus(ChartPart part)
    {
        if (part.MissingSlot != null)
        {
            var missingName = Loc.GetString($"arcane-surgery-chart-part-{part.Target!.Value.ToString().ToLowerInvariant()}");
            return new PartStatus(missingName, WoundableSeverity.Severed, false, OpenFlags.None);
        }

        return _partStatus[part.Entity];
    }

    private PartStatus GetPartStatus(EntityUid part)
    {
        var flags = OpenFlags.None;
        if (_entities.HasComponent<IncisionOpenComponent>(part))
            flags |= OpenFlags.Incision;
        if (_entities.HasComponent<SkinRetractedComponent>(part))
            flags |= OpenFlags.Retracted;
        if (_entities.HasComponent<BleedersClampedComponent>(part))
            flags |= OpenFlags.Clamped;
        if (_entities.HasComponent<BonesSawedComponent>(part))
            flags |= OpenFlags.Sawed;
        if (_entities.HasComponent<BonesOpenComponent>(part))
            flags |= OpenFlags.Cavity;

        _entities.TryGetComponent<WoundableComponent>(part, out var wounds);
        return new PartStatus(Name(part), wounds?.WoundableSeverity ?? WoundableSeverity.Healthy,
            wounds != null && wounds.Bleeds > 0, flags);
    }

    private string? GetInteractionWarning(EntityUid user)
    {
        if (!_actionBlocker.CanInteract(user, _patient) ||
            (_part is { } selected && !_actionBlocker.CanInteract(user, selected.Entity)))
            return Loc.GetString("arcane-surgery-chart-cannot-operate");
        if (!_surgery.IsLyingDown(_patient, user, popup: false))
            return Loc.GetString("surgery-error-laying");

        return null;
    }

    private void UpdateWoundHint(EntityUid part, bool show)
    {
        if (!show || !_entities.TryGetComponent<WoundableComponent>(part, out var tissue))
        {
            NoTreatableWounds.Visible = false;
            return;
        }

        // An existing wound can be ineligible for treatment. Never describe it as absent.
        var damageOnly = tissue.WoundableSeverity == WoundableSeverity.Healthy &&
            tissue.Wounds is { Count: 0, PvsDetachedEntities.Count: 0 } && HasLocalDamage(part);
        NoTreatableWounds.Visible = damageOnly || tissue.WoundableSeverity != WoundableSeverity.Healthy ||
            tissue.Wounds is { Count: > 0 };
        if (_shownDamageOnly == damageOnly)
            return;

        _shownDamageOnly = damageOnly;
        NoTreatableWounds.SetMessage(Loc.GetString(damageOnly
            ? "arcane-surgery-chart-damage-without-wounds"
            : "arcane-surgery-chart-no-treatable-wounds"));
    }

    private bool HasLocalDamage(EntityUid part)
    {
        if (_damage.GetTotalDamage(part) <= 0)
            return false;

        var damage = _damage.GetAllDamage(part);
        foreach (var (type, amount) in damage.DamageDict)
        {
            if (amount <= 0)
                continue;

            EntProtoId id = damage.GetWoundId(type);
            if (_prototypes.TryIndex(id, out var prototype) &&
                prototype.TryComp<WoundComponent>(out var wound, _entities.ComponentFactory) &&
                (!wound.AffectsIntegrity || wound.IsScar))
                continue;

            return true;
        }

        return false;
    }

    private void UpdateOperations(EntityUid user, string? warning)
    {
        _eligible.Clear();
        _requirements.Clear();
        _stepChecks.Clear();
        _entries.Clear();
        _steps.Clear();

        if (_part is not { } selection)
        {
            NoTreatableWounds.Visible = false;
            Empty.Text = Loc.GetString(_nativeTargetUnavailable
                ? "arcane-surgery-chart-target-unavailable"
                : "arcane-surgery-chart-select-part");
            Empty.Visible = true;
            Operations.Visible = false;
            OperationsView.Visible = false;
            CurrentOperations.Visible = false;
            ClosingOperations.Visible = false;
            return;
        }

        var part = selection.Entity;
        bool? hasHealableWounds = null;
        var predicates = 0;
        foreach (var id in _surgery.AllSurgeries)
        {
            if (!TryGetSurgery(id, out var surgery))
                continue;

            if (selection.MissingSlot is { } slot &&
                (!_entities.TryGetComponent<SurgeryPartRemovedConditionComponent>(surgery, out var removal) ||
                 removal.Category != slot))
                continue;

            var ev = new SurgeryValidEvent(_patient, part, user);
            _entities.EventBus.RaiseLocalEvent(surgery, ref ev);
            if (ev.HasHealableWounds is { } healable)
                hasHealableWounds = hasHealableWounds == true || healable;
            predicates++;
            if (!ev.Cancelled)
                _eligible.Add((id, surgery));
        }

        _prof.WriteValue("Surgery chart eligibility predicates", predicates);

        var ignoreOrder = new SurgeryIgnorePreviousStepsEvent();
        _entities.EventBus.RaiseLocalEvent(user, ref ignoreOrder);
        if (!ignoreOrder.Handled)
        {
            foreach (var (_, surgery) in _eligible)
            {
                var requirement = _surgery.GetRequirement(surgery, part);
                while (requirement is { } dependency && _requirements.Add(dependency) &&
                       TryGetSurgery(dependency, out var required))
                    requirement = _surgery.GetRequirement(required, part);
            }
        }

        var active = GetActiveStep(user, part);
        var expandedValid = false;
        foreach (var (id, surgery) in _eligible)
        {
            // A selected plan already lists its prerequisites. Without a plan, keep the active procedure visible.
            if (_requirements.Contains(id) && _expanded != id && !(_expanded == null && active?.Surgery == id))
                continue;

            BuildChain(id, surgery, part);
            var next = _surgery.GetNextStep(_patient, part, surgery, user);
            if (surgery.Comp.Priority > 0 && next == null)
                continue; // Nothing to close.

            var anyOrder = next is { Step: < 0 };
            var (done, total) = CountProgress(part, anyOrder);
            EntProtoId? chosenStep = null;
            if (anyOrder && _expanded == id &&
                GetConfirmedPlan(user, selection) is { Step: { } selectedStep } plan && plan.Surgery == id &&
                surgery.Comp.Steps.Contains(selectedStep) && !StepComplete(part, surgery, selectedStep))
                chosenStep = selectedStep;

            var step = chosenStep is { } chosen ? GetStepInfo(chosen, part) :
                next is { Step: >= 0 } found ? GetStepInfo(found.Surgery.Comp.Steps[found.Step], part) : null;
            var indication = next == null ? null : GetIndication(surgery, part);
            var implant = GetImplant(surgery, part);
            var description = Name(surgery);
            var group = surgery.Comp.Priority > 0 ? ChartGroup.Closing :
                _expanded == id || active?.Surgery == id ? ChartGroup.Current :
                indication != null ? ChartGroup.Indicated :
                implant != null ? ChartGroup.Implants : GetPurpose(surgery);
            _entries.Add(new SurgeryChartOperation(id,
                implant is { } device ? Loc.GetString(device.Name) : description,
                description, implant?.Action, surgery.Comp.Priority, done, total, step, anyOrder && step == null,
                group, indication));

            if (_expanded != id)
                continue;

            expandedValid = true;
            CollectSteps(user, part, next, warning, active, chosenStep);
        }

        if (!expandedValid && _expanded is { } disappeared)
        {
            _expanded = null;
            if (GetConfirmedPlan(user, selection) is { } plan && plan.Surgery == disappeared)
                OnPlanClearRequested?.Invoke(new ArcaneSurgeryClearPlanBuiMsg(_entities.GetNetEntity(part), disappeared, plan.Step));
        }

        // A part can have no surface wound but still need treatment of its bone or internal organ.
        UpdateWoundHint(part, selection.MissingSlot == null && hasHealableWounds == false
            && !_entries.Exists(static entry => entry.Indication != null));

        Operations.Visible = _entries.Count > 0;
        OperationsView.Visible = _entries.Exists(entry => !IsPinned(entry.Group));
        ToolsHint.Visible = _expanded == null;
        CurrentOperations.Visible = _entries.Exists(entry => entry.Group == ChartGroup.Current);
        ClosingOperations.Visible = _entries.Exists(entry => entry.Group == ChartGroup.Closing);
        Empty.Visible = _entries.Count == 0;
        Empty.Text = Loc.GetString("arcane-surgery-chart-no-operations");
        _entries.Sort(static (first, second) =>
        {
            var group = first.Group.CompareTo(second.Group);
            if (group != 0)
                return group;
            var priority = first.Priority.CompareTo(second.Priority);
            return priority == 0 ? string.Compare(first.Name, second.Name, StringComparison.CurrentCulture) : priority;
        });

        var layoutChanged = _layout.Count != _entries.Count;
        for (var i = 0; i < _entries.Count && !layoutChanged; i++)
            layoutChanged = _layout[i] != (_entries[i].Id, _entries[i].Group);
        if (layoutChanged)
            RebuildOperationControls();

        var culture = _loc.DefaultCulture;
        if (layoutChanged || _shownSectionCulture != culture)
        {
            UpdateGroupButtons();
            _shownSectionCulture = culture;
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var row = _rows[i];
            var expanded = _expanded == entry.Id;
            row.Visible = IsPinned(entry.Group) || _openGroups.Contains(entry.Group);
            row.SetOperation(entry, expanded);
            if (expanded)
                row.SetSteps(_steps);
        }
    }

    private void RebuildOperationControls()
    {
        // Do not reset hover and scroll on routine anatomy or hand updates. Only
        // rebuild controls when the chart's section or operation order changes.
        Operations.DisposeAllChildren();
        CurrentOperations.DisposeAllChildren();
        ClosingOperations.DisposeAllChildren();
        _layout.Clear();
        _rows.Clear();
        _groupButtons.Clear();

        foreach (var entries in _entries.GroupBy(entry => entry.Group))
        {
            var group = entries.Key;
            var pinned = IsPinned(group);
            var container = group switch
            {
                ChartGroup.Current => CurrentOperations,
                ChartGroup.Closing => ClosingOperations,
                _ => Operations,
            };
            if (!pinned)
            {
                var toggle = new MedicalChartButton
                {
                    HorizontalExpand = true,
                    ToggleMode = true,
                    MinHeight = 32,
                    Margin = new Thickness(0, 3, 0, 0),
                };
                toggle.UseMedicalChartStyle();
                toggle.Label.HorizontalAlignment = HAlignment.Left;
                toggle.AddChild(new Label
                {
                    Text = entries.Count().ToString(),
                    HorizontalAlignment = HAlignment.Right,
                    VerticalAlignment = VAlignment.Center,
                    FontColorOverride = group == ChartGroup.Indicated ? Color.FromHex("#E0A93F") : ChartMuted,
                    Margin = new Thickness(0, 0, 4, 0),
                });
                if (group == ChartGroup.Indicated)
                {
                    toggle.Label.FontColorOverride = Color.FromHex("#E8C47A");
                    toggle.AddChild(new PanelContainer
                    {
                        PanelOverride = new StyleBoxFlat(Color.FromHex("#E0A93F")),
                        MinWidth = 3,
                        HorizontalAlignment = HAlignment.Left,
                        VerticalExpand = true,
                    });
                }
                toggle.OnPressed += _ => ToggleGroup(group);
                _groupButtons.Add((group, toggle));
                container.AddChild(toggle);
            }

            foreach (var entry in entries)
            {
                var row = new SurgeryChartRow();
                if (!pinned)
                    row.Margin = new Thickness(12, 0, 0, 0);
                var id = entry.Id;
                row.Header.OnPressed += _ => SelectOperation(id);
                row.OnStepSelected += SelectStep;
                _rows.Add(row);
                _layout.Add((entry.Id, group));
                container.AddChild(row);
            }
        }
    }

    private static bool IsPinned(ChartGroup group) => group is ChartGroup.Current or ChartGroup.Closing;

    private static string GroupName(ChartGroup group)
        => Loc.GetString($"arcane-surgery-chart-group-{group.ToString().ToLowerInvariant()}");

    private void ToggleGroup(ChartGroup group)
    {
        if (!_openGroups.Add(group))
            _openGroups.Remove(group);
        UpdateGroupButtons();
        for (var i = 0; i < _layout.Count; i++)
        {
            if (_layout[i].Item2 == group)
                _rows[i].Visible = _openGroups.Contains(group);
        }
    }

    private void UpdateGroupButtons()
    {
        foreach (var (group, button) in _groupButtons)
        {
            button.Pressed = _openGroups.Contains(group);
            button.Text = $"{(button.Pressed ? "▼" : "▶")}  {GroupName(group)}";
        }
    }

    // Called only for operations that passed the same patient/part/technology checks as surgery.
    // Generic HP loss or merely having an organ is never a reason to recommend a procedure.
    private LocId? GetIndication(Entity<SurgeryComponent> operation, EntityUid part)
    {
        // Clamping allows the surgeon to finish stitching even after bleeding has stopped.
        if (_entities.TryGetComponent<SurgeryBleedsPresentConditionComponent>(operation, out var bleeding)
            && !bleeding.Inverted && _partStatus.TryGetValue(part, out var status)
            && status.Bleeding && (status.Opened & OpenFlags.Clamped) == 0)
            return "arcane-surgery-chart-indication-bleeding";

        if (_indications.TryGetValue(operation.Owner, out var cached))
            return cached;

        return _indications[operation.Owner] = ClassifyIndication(operation);
    }

    private LocId? ClassifyIndication(Entity<SurgeryComponent> operation)
    {
        if (_entities.HasComponent<SurgeryBrainDamagedConditionComponent>(operation) && HasStep<SurgeryBrainTreatmentComponent>())
            return "arcane-surgery-chart-indication-brain";

        if (_entities.TryGetComponent<SurgeryTraumaPresentConditionComponent>(operation, out var trauma)
            && !trauma.Inverted)
        {
            foreach (var id in operation.Comp.Steps)
            {
                if (_surgery.GetSingleton(id) is not { } step ||
                    !_entities.TryGetComponent<SurgeryTraumaTreatmentStepComponent>(step, out var treatment) ||
                    treatment.TraumaType != trauma.TraumaType)
                    continue;

                if (trauma.TraumaType == TraumaType.BoneDamage)
                    return "arcane-surgery-chart-indication-bone";
                if (trauma.TraumaType == TraumaType.OrganDamage)
                    return "arcane-surgery-chart-indication-organ";
            }
        }

        if (!_entities.TryGetComponent<SurgeryWoundedConditionComponent>(operation, out var wounds) || !HasStep<SurgeryTendWoundsEffectComponent>())
            return null;

        // A combined condition succeeds for either damage group: never guess that both are present.
        if (wounds.AdditionalGroups.Count != 0)
            return "arcane-surgery-chart-indication-wounds";

        return wounds.DamageGroup.Id switch
        {
            "Brute" => "arcane-surgery-chart-indication-brute",
            "Burn" => "arcane-surgery-chart-indication-burn",
            _ => "arcane-surgery-chart-indication-wounds",
        };

        bool HasStep<T>() where T : Component
        {
            foreach (var id in operation.Comp.Steps)
                if (_surgery.GetSingleton(id) is { } step && _entities.HasComponent<T>(step))
                    return true;

            return false;
        }
    }

    // Preparation, insertion and removal share an organ category, but have different surgery IDs.
    private (LocId Name, LocId Action)? GetImplant(EntityUid operation, EntityUid part)
    {
        ProtoId<OrganCategoryPrototype> category;
        LocId action;
        if (_entities.TryGetComponent<SurgeryOrganConditionComponent>(operation, out var organ))
        {
            category = organ.Organ;
            if (!organ.Inverse)
                action = "arcane-surgery-chart-remove";
            else if (organ.Reattaching && _bodyPart.GetOrgan(part, organ.Organ) is { } inserted &&
                     _entities.HasComponent<OrganReattachedComponent>(inserted))
                action = "arcane-surgery-chart-finish";
            else
                action = "arcane-surgery-chart-install";
        }
        else if (_entities.TryGetComponent<SurgeryOrganSlotConditionComponent>(operation, out var slot) && slot.Inverse)
        {
            category = slot.OrganSlot;
            action = "arcane-surgery-chart-prepare";
        }
        else
            return null;

        return _prototypes.TryIndex(category, out var prototype) && prototype.SurgeryImplantName is { } name
            ? (name, action)
            : null;
    }

    // Only classify the operation's own steps: a shared incision is not its purpose.
    // Unknown/modded operations stay selectable in Other.
    private ChartGroup GetPurpose(Entity<SurgeryComponent> operation)
    {
        if (_purposes.TryGetValue(operation.Owner, out var cached))
            return cached;

        var purpose = ChartGroup.Other;
        foreach (var id in operation.Comp.Steps)
        {
            if (_surgery.GetSingleton(id) is not { } step)
                continue;

            if (_entities.HasComponent<SurgeryAutopsyComponent>(step) ||
                _entities.HasComponent<SurgeryDissectionComponent>(step))
            {
                purpose = ChartGroup.Diagnostics;
                break;
            }
            if (_entities.HasComponent<SurgeryAddPartStepComponent>(step) ||
                _entities.HasComponent<SurgeryRemovePartStepComponent>(step) ||
                _entities.HasComponent<SurgeryAffixPartStepComponent>(step))
            {
                purpose = ChartGroup.Limbs;
                break;
            }
            if (_entities.HasComponent<SurgeryStepCavityEffectComponent>(step))
            {
                purpose = ChartGroup.Cavities;
                break;
            }
            if (_entities.HasComponent<SurgeryDentalImplantStepComponent>(step))
            {
                purpose = ChartGroup.Implants;
                break;
            }
            if (_entities.HasComponent<SurgeryAddOrganSlotStepComponent>(step))
            {
                purpose = _entities.TryGetComponent<SurgeryOrganSlotConditionComponent>(operation, out var slot)
                    && slot.OrganSlot.Id is "Tail" or "Wings" ? ChartGroup.Limbs : ChartGroup.Organs;
                break;
            }
            if (_entities.HasComponent<SurgeryAddOrganStepComponent>(step) ||
                _entities.HasComponent<SurgeryRemoveOrganStepComponent>(step))
            {
                purpose = ChartGroup.Organs;
                break;
            }
            if (_entities.HasComponent<SurgeryRevivalStepComponent>(step) ||
                _entities.HasComponent<SurgeryTendWoundsEffectComponent>(step) ||
                _entities.HasComponent<SurgeryBleedsTreatmentStepComponent>(step) ||
                _entities.HasComponent<SurgeryTraumaTreatmentStepComponent>(step))
                purpose = ChartGroup.Treatment;
        }

        if (purpose == ChartGroup.Other &&
            (_entities.HasComponent<SurgeryWoundedConditionComponent>(operation) ||
             _entities.HasComponent<SurgeryTraumaPresentConditionComponent>(operation) ||
             _entities.HasComponent<SurgeryBleedsPresentConditionComponent>(operation)))
            purpose = ChartGroup.Treatment;
        return _purposes[operation.Owner] = purpose;
    }

    public void SelectOperation(EntProtoId id)
    {
        if (_part is not { } part || !_entries.Exists(entry => entry.Id == id))
            return;

        _expanded = _expanded == id ? (EntProtoId?) null : id;
        SendPlan(part, _expanded);
        Refresh();
    }

    private void SelectStep(SurgeryChartStep step)
    {
        if (_part is not { } part || _expanded != step.Surgery || !step.Selectable || !_steps.Contains(step))
            return;

        SendPlan(part, step.Surgery, step.Info.Id);
    }

    private (int Done, int Total) CountProgress(EntityUid part, bool anyOrder)
    {
        var done = 0;
        var total = 0;
        foreach (var (_, surgery) in _chain)
        {
            foreach (var step in surgery.Comp.Steps)
            {
                // In ordered operations later conditions may already hold before preparation.
                if ((anyOrder || done == total) && StepComplete(part, surgery, step))
                    done++;
                total++;
            }
        }

        return (done, total);
    }

    private void CollectSteps(EntityUid user, EntityUid part, (Entity<SurgeryComponent> Surgery, int Step)? next,
        string? warning, SurgeryDoAfterEvent? active, EntProtoId? chosenStep)
    {
        var waiting = false;
        foreach (var (id, surgery) in _chain)
        {
            for (var i = 0; i < surgery.Comp.Steps.Count; i++)
            {
                var step = surgery.Comp.Steps[i];
                if (GetStepInfo(step, part) is not { } info || _surgery.GetSingleton(step) is not { } stepEntity)
                    continue;

                var status = SurgeryChartStepStatus.Locked;
                if (active?.Surgery == id && active.Step == step)
                    status = SurgeryChartStepStatus.Active;
                else if (StepComplete(part, surgery, step))
                    status = waiting ? SurgeryChartStepStatus.Satisfied : SurgeryChartStepStatus.Complete;
                else if (next is { } found && found.Surgery.Owner == surgery.Owner &&
                         (found.Step < 0 || found.Step == i))
                    status = SurgeryChartStepStatus.Next;

                waiting |= status is SurgeryChartStepStatus.Active or SurgeryChartStepStatus.Next;
                string? reason = null;
                if (status == SurgeryChartStepStatus.Next)
                {
                    reason = warning ??
                        (active == null ? null : Loc.GetString("arcane-surgery-chart-step-active"));
                    if (reason == null &&
                        !_surgery.CanPerformStepWithHeld(user, _patient, part, stepEntity, false, out reason))
                        reason ??= Loc.GetString("surgery-ui-window-steps-error-tools");
                }

                var anyOrder = next is { Step: < 0 } unordered && unordered.Surgery.Owner == surgery.Owner;
                _steps.Add(new SurgeryChartStep(id, info, Name(surgery), status, reason,
                    anyOrder && status == SurgeryChartStepStatus.Next && reason == null, anyOrder && chosenStep == step));
            }
        }
    }

    private bool StepComplete(EntityUid part, EntityUid surgery, EntProtoId step)
    {
        if (_stepChecks.TryGetValue((surgery, step), out var complete))
            return complete;
        complete = _surgery.IsStepComplete(_patient, part, step, surgery);
        _stepChecks.Add((surgery, step), complete);
        return complete;
    }

    private SurgeryDoAfterEvent? GetActiveStep(EntityUid user, EntityUid part)
    {
        if (!_entities.TryGetComponent<DoAfterComponent>(user, out var doAfter))
            return null;

        foreach (var attempt in doAfter.DoAfters.Values)
        {
            if (!attempt.Completed && !attempt.Cancelled &&
                attempt.Args.EventTarget == _patient && attempt.Args.Target == part &&
                attempt.Args.Event is SurgeryDoAfterEvent surgery)
                return surgery;
        }

        return null;
    }

    private void BuildChain(EntProtoId id, Entity<SurgeryComponent> surgery, EntityUid part)
    {
        _visited.Clear();
        _chain.Clear();
        while (_visited.Add(id))
        {
            _chain.Add((id, surgery));
            if (_surgery.GetRequirement(surgery, part) is not { } required || !TryGetSurgery(required, out surgery))
                break;
            id = required;
        }

        _chain.Reverse();
    }

    private bool TryGetSurgery(EntProtoId id, out Entity<SurgeryComponent> surgery)
    {
        if (_surgery.GetSingleton(id) is { } singleton &&
            _entities.TryGetComponent<SurgeryComponent>(singleton, out var component))
        {
            surgery = (singleton, component);
            return true;
        }

        surgery = default;
        return false;
    }

    private SurgeryChartStepInfo? GetStepInfo(EntProtoId id, EntityUid part)
    {
        if (_surgery.GetSingleton(id) is not { } step)
            return null;

        var presentation = (step, _entities.HasComponent<RoboticBodyPartComponent>(part));
        if (!_stepPresentation.TryGetValue(presentation, out var info))
        {
            var requirements = new List<(LocId, BaseSurgeryToolComponent)>();
            if (_robotic.GetTool(step, part) is { } tools)
            {
                foreach (var (key, tool) in tools)
                {
                    if (tool.Component is BaseSurgeryToolComponent required)
                        requirements.Add(($"arcane-surgery-chart-tool-{key.ToLowerInvariant()}", required));
                }
            }

            _entities.TryGetComponent<SpriteComponent>(step, out var sprite);
            var icon = _robotic.GetIcon(step, part) is { } roboticIcon ? _sprites.Frame0(roboticIcon) : sprite?.Icon?.Default;
            info = (requirements, icon);
            _stepPresentation.Add(presentation, info);
        }

        return new SurgeryChartStepInfo(id, _robotic.GetStepName(step, part), info.Tools, info.Icon);
    }

    private Texture GetTexture(TargetBodyPart target, string category, string state)
    {
        if (_textures.TryGetValue((target, state), out var texture))
            return texture;

        var path = new ResPath($"/Textures/_Shitmed/Interface/Targeting/Status/{category.ToLowerInvariant()}.rsi");
        texture = _sprites.Frame0(new SpriteSpecifier.Rsi(path, state));
        _textures.Add((target, state), texture);
        return texture;
    }

    private new string Name(EntityUid uid)
        => _entities.TryGetComponent<MetaDataComponent>(uid, out var meta) ? meta.EntityName : string.Empty;

    private readonly record struct ChartPart(EntityUid Entity, TargetBodyPart? Target,
        ProtoId<OrganCategoryPrototype>? MissingSlot);
    private readonly record struct PartStatus(string Name, WoundableSeverity Severity, bool Bleeding, OpenFlags Opened);

    [Flags]
    private enum OpenFlags : byte { None = 0, Incision = 1, Retracted = 2, Clamped = 4, Sawed = 8, Cavity = 16 }
}
