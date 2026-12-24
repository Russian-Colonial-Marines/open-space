// <Trauma>
using Content.Trauma.Common.Paper;
// </Trauma>
using System.Linq;
using Content.Shared.Administration.Logs;
using Content.Shared.UserInterface;
using Content.Shared.Database;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Random.Helpers;
using Content.Shared.Popups;
using Content.Shared.Tag;
using Robust.Shared.Player;
using Robust.Shared.Audio.Systems;
using static Content.Shared.Paper.PaperComponent;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

// Arcane-Start
using System.Diagnostics.CodeAnalysis;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.Network;
// Arcane-End

namespace Content.Shared.Paper;

public sealed partial class PaperSystem : EntitySystem
{
    [Dependency] private ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popupSystem = default!;
    [Dependency] private TagSystem _tagSystem = default!;
    [Dependency] private SharedUserInterfaceSystem _uiSystem = default!;
    [Dependency] private MetaDataSystem _metaSystem = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    // Arcane-Start
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private INetManager _net = default!;
    // Arcane-End

    [Dependency] private EntityQuery<PaperComponent> _paperQuery = default!;

    private static readonly ProtoId<TagPrototype> WriteIgnoreStampsTag = "WriteIgnoreStamps";
    private static readonly ProtoId<TagPrototype> WriteTag = "Write";


    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PaperComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PaperComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<PaperComponent, BeforeActivatableUIOpenEvent>(BeforeUIOpen);
        SubscribeLocalEvent<PaperComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<PaperComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<PaperComponent, PaperInputTextMessage>(OnInputTextMessage);
        // Arcane-Start
        Subs.BuiEvents<PaperComponent>(PaperUiKey.Key, subs =>
        {
            subs.Event<PaperEditModeQueryMessage>(OnEditModeQuery);
            subs.Event<BoundUIClosedEvent>(OnPaperUiClosed);
        });
        // Arcane-End

        SubscribeLocalEvent<RandomPaperContentComponent, MapInitEvent>(OnRandomPaperContentMapInit);

        SubscribeLocalEvent<ActivateOnPaperOpenedComponent, PaperWriteEvent>(OnPaperWrite);
    }

    private void OnMapInit(Entity<PaperComponent> entity, ref MapInitEvent args)
    {
        if (!string.IsNullOrEmpty(entity.Comp.Content))
        {
            SetContent(entity, Loc.TryGetString(entity.Comp.Content, out var content) ? content : entity.Comp.Content); // Trauma - use TryGetString and fallback to the string itself
        }
    }

    private void OnInit(Entity<PaperComponent> entity, ref ComponentInit args)
    {
        UpdateUserInterface(entity);

        if (TryComp<AppearanceComponent>(entity, out var appearance))
        {
            if (entity.Comp.Content != "")
                _appearance.SetData(entity, PaperVisuals.Status, PaperStatus.Written, appearance);

            if (entity.Comp.StampState != null)
                _appearance.SetData(entity, PaperVisuals.Stamp, entity.Comp.StampState, appearance);
        }
    }

    private void BeforeUIOpen(Entity<PaperComponent> entity, ref BeforeActivatableUIOpenEvent args)
    {
        EndEditing(entity, args.User); // Arcane-Edit: Reset only the opening viewer.
        UpdateUserInterface(entity);
    }

    private void OnExamined(Entity<PaperComponent> entity, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        using (args.PushGroup(nameof(PaperComponent)))
        {
            if (entity.Comp.Content != "")
            {
                args.PushMarkup(
                    Loc.GetString(
                        "paper-component-examine-detail-has-words",
                        ("paper", entity)
                    )
                );
            }

            if (entity.Comp.StampedBy.Count > 0)
            {
                var commaSeparated =
                    string.Join(", ", entity.Comp.StampedBy.Select(s => Loc.TryGetString(s.StampedName, out var stamped) ? stamped : s.StampedName)); // Trauma - use TryGetString because of signatures setting it to non-loc string
                args.PushMarkup(
                    Loc.GetString(
                        "paper-component-examine-detail-stamped-by",
                        ("paper", entity),
                        ("stamps", commaSeparated))
                );
            }
        }
    }

    private void OnInteractUsing(Entity<PaperComponent> entity, ref InteractUsingEvent args)
    {
        if (_tagSystem.HasTag(args.Used, WriteTag))
        {
            // Arcane-Edit-Start: Select the writing tool supplied by the owning container.
            var tool = ResolveWritingTool(entity, args.User, args.Used).Tool;
            if (tool is { } pen && _tagSystem.HasTag(pen, WriteTag))
                TryOpenEditorWithTool(entity, args.User, pen);
            // Arcane-Edit-End
            args.Handled = true;
            return;
        }

        // If a stamp, attempt to stamp paper
        if (TryComp<StampComponent>(args.Used, out var stampComp) && TryStamp(entity, GetStampInfo(stampComp), stampComp.StampState, args.User)) // Arcane-Edit: TryStamp(entity, GetStampInfo(stampComp), stampComp.StampState) > TryStamp(entity, GetStampInfo(stampComp), stampComp.StampState, args.User)
        {
            // Arcane-Start: Report successful use of the stamp
            var stampImprinted = new Content.Arcane.Common.Paper.StampImprintedEvent();
            RaiseLocalEvent(args.Used, ref stampImprinted);
            // Arcane-End
            // successfully stamped, play popup
            var stampPaperOtherMessage = Loc.GetString("paper-component-action-stamp-paper-other",
                    ("user", args.User),
                    ("target", args.Target),
                    ("stamp", args.Used));
            var stampPaperSelfMessage = Loc.GetString("paper-component-action-stamp-paper-self",
                    ("target", args.Target),
                    ("stamp", args.Used));
            _popupSystem.PopupEntity(stampPaperSelfMessage, stampPaperOtherMessage, args.User, args.User);

            _audio.PlayPredicted(stampComp.Sound, entity, args.User);

            UpdateUserInterface(entity);
        }
    }

    // Arcane-Start
    /// <summary>
    ///     Opens the read view for a paper after the caller validates reachability.
    /// </summary>
    public void OpenReadView(Entity<PaperComponent> paper, EntityUid user)
    {
        _uiSystem.OpenUi(paper.Owner, PaperUiKey.Key, user);
        EndEditing(paper, user);
        UpdateUserInterface(paper);
    }

    /// <summary>
    ///     Opens the native editor using the current writing tool. Shows the fallback only when
    ///     no more specific reason for denial applies.
    /// </summary>
    public bool TryOpenEditor(Entity<PaperComponent> paper, EntityUid user, LocId? fallback = null)
    {
        if (!CanUseWritingTool(paper, user, out var pen))
            return DenyWrite(paper, user, fallback);

        return TryOpenEditorWithTool(paper, user, pen.Value, fallback);
    }

    private bool TryOpenEditorWithTool(Entity<PaperComponent> paper, EntityUid user, EntityUid pen, LocId? fallback = null)
    {
        if (!CanMutatePaper(paper))
            return DenyWrite(paper, user, fallback);

        if (paper.Comp.EditingDisabled)
            return DenyWrite(paper, user, "paper-tamper-proof-modified-message");

        if (paper.Comp.StampedBy.Count > 0 && !_tagSystem.HasTag(pen, WriteIgnoreStampsTag))
            return DenyWrite(paper, user, fallback);

        var attempt = new PaperWriteAttemptEvent(paper);
        RaiseLocalEvent(user, ref attempt);
        if (attempt.Cancelled)
            return DenyWrite(paper, user, attempt.FailReason is { } reason ? new LocId(reason) : fallback);

        var write = new PaperWriteEvent(user, paper);
        RaiseLocalEvent(pen, ref write);
        _uiSystem.OpenUi(paper.Owner, PaperUiKey.Key, user);
        if (_net.IsServer && _uiSystem.IsUiOpen(paper.Owner, PaperUiKey.Key, user))
        {
            paper.Comp.Editors.Add(user);
            SendEditMode(paper, user);
        }
        UpdateUserInterface(paper);
        return true;
    }

    /// <summary>
    ///     Switches this viewer to reading without changing any other open paper window.
    /// </summary>
    public void EndEditing(Entity<PaperComponent> paper, EntityUid user)
    {
        if (!_net.IsServer)
            return;

        paper.Comp.Editors.Remove(user);
        SendEditMode(paper, user);
    }

    private void SendEditMode(Entity<PaperComponent> paper, EntityUid user)
        => _uiSystem.ServerSendUiMessage(paper.Owner, PaperUiKey.Key,
            new PaperEditModeMessage(paper.Comp.Editors.Contains(user)), user);

    private void OnEditModeQuery(Entity<PaperComponent> paper, ref PaperEditModeQueryMessage args)
    {
        if (_net.IsServer)
            SendEditMode(paper, args.Actor);
    }

    private void OnPaperUiClosed(Entity<PaperComponent> paper, ref BoundUIClosedEvent args)
    {
        if (_net.IsServer && Equals(args.UiKey, PaperUiKey.Key))
        {
            paper.Comp.Editors.Remove(args.Actor);
            paper.Comp.LastSaves.Remove(args.Actor);
        }
    }

    private bool DenyWrite(Entity<PaperComponent> paper, EntityUid user, LocId? reason)
    {
        if (reason is { } key)
            _popupSystem.PopupEntity(Loc.GetString(key), paper, user);

        return false;
    }
    // Arcane-End

    private static StampDisplayInfo GetStampInfo(StampComponent stamp)
    {
        return new StampDisplayInfo
        {
            StampedName = stamp.StampedName,
            StampedColor = stamp.StampedColor, // Arcane-Edit: Carry optional graphical imprint
            StampLargeIcon = stamp.StampLargeIcon, // Arcane
        };
    }

    private void OnInputTextMessage(Entity<PaperComponent> entity, ref PaperInputTextMessage args)
    {
        // Arcane-Start
        if (!_net.IsServer)
            return;

        if (args.SaveId != Guid.Empty && entity.Comp.LastSaves.TryGetValue(args.Actor, out var saved) &&
            saved.SaveId == args.SaveId)
        {
            _uiSystem.ServerSendUiMessage(entity.Owner, PaperUiKey.Key, saved, args.Actor);
            return;
        }

        if (!CanWrite(entity, args.Actor, out _) || args.Text.Length > entity.Comp.ContentSize)
        {
            SendSaveResult(entity, args, false);
            return;
        }
        // Arcane-End
        var ev = new PaperWriteAttemptEvent(entity.Owner);
        RaiseLocalEvent(args.Actor, ref ev);
        if (ev.Cancelled)
        {
            SendSaveResult(entity, args, false); // Arcane
            return;
        }

        // Arcane-Start
        if (args.ExpectedRevision != entity.Comp.ContentRevision)
        {
            SendSaveResult(entity, args, false, conflict: true);
            return;
        }
        // Arcane-End
        if (args.Text.Length <= entity.Comp.ContentSize)
        {
            SetContent(entity, args.Text, args.Actor); // Trauma - pass user

            var paperStatus = string.IsNullOrWhiteSpace(args.Text) ? PaperStatus.Blank : PaperStatus.Written;

            if (TryComp<AppearanceComponent>(entity, out var appearance))
                _appearance.SetData(entity, PaperVisuals.Status, paperStatus, appearance);

            if (TryComp(entity, out MetaDataComponent? meta))
                _metaSystem.SetEntityDescription(entity, "", meta);

            _adminLogger.Add(LogType.Chat,
                LogImpact.Low,
                $"{ToPrettyString(args.Actor):player} has written on {ToPrettyString(entity):entity} the following text: {args.Text}");

            _audio.PlayPvs(entity.Comp.Sound, Transform(entity).Coordinates); // Arcane-Edit: The server-only save must include its author.
        }

        // Arcane-Edit-Start: The acknowledgement controls this client's editor; other editors stay open.
        entity.Comp.Editors.Remove(args.Actor);
        SendSaveResult(entity, args, true);
        // Arcane-Edit-End
    }

    // Arcane-Start
    private void SendSaveResult(Entity<PaperComponent> paper, PaperInputTextMessage request, bool accepted, bool conflict = false)
    {
        var result = new PaperSaveResultMessage(request.SaveId, accepted, paper.Comp.ContentRevision, conflict);
        if (accepted && request.SaveId != Guid.Empty)
            paper.Comp.LastSaves[request.Actor] = result;

        _uiSystem.ServerSendUiMessage(paper.Owner, PaperUiKey.Key, result, request.Actor);
    }
    // Arcane-End

    private void OnRandomPaperContentMapInit(Entity<RandomPaperContentComponent> ent, ref MapInitEvent args)
    {
        if (!_paperQuery.TryComp(ent, out var paperComp))
        {
            Log.Warning($"{ToPrettyString(ent)} has a {nameof(RandomPaperContentComponent)} but no {nameof(PaperComponent)}!");
            RemCompDeferred(ent, ent.Comp);
            return;
        }
        var dataset = ProtoMan.Index(ent.Comp.Dataset);
        // Intentionally not using the Pick overload that directly takes a LocalizedDataset,
        // because we want to get multiple attributes from the same pick.
        var pick = _random.Pick(dataset.Values);

        // Name
        _metaSystem.SetEntityName(ent, Loc.GetString(pick));
        // Description
        _metaSystem.SetEntityDescription(ent, Loc.GetString($"{pick}.desc"));
        // Content
        SetContent((ent, paperComp), Loc.GetString($"{pick}.content"));

        // Our work here is done
        RemCompDeferred(ent, ent.Comp);
    }

    private void OnPaperWrite(Entity<ActivateOnPaperOpenedComponent> entity, ref PaperWriteEvent args)
    {
        _interaction.UseInHandInteraction(args.User, entity);
    }

    /// <summary>
    ///     Accepts the name and state to be stamped onto the paper, returns true if successful.
    /// </summary>
    public bool TryStamp(Entity<PaperComponent> entity, StampDisplayInfo stampInfo, string spriteStampState, EntityUid? user = null) // Arcane-Edit: spriteStampState) > spriteStampState, EntityUid? user = null)
    {
        // Arcane-Start: Preserve system-generated imprints, but allow a holder to block a player's stamp.
        if (user != null && !CanMutatePaper(entity))
            return false;
        // Arcane-End

        if (!entity.Comp.StampedBy.Contains(stampInfo))
        {
            entity.Comp.StampedBy.Add(stampInfo);
            var ev = new PaperStampAppliedEvent(user); // Arcane-Edit: new PaperStampAppliedEvent() > new PaperStampAppliedEvent(user)
            RaiseLocalEvent(entity, ref ev); // Arcane
            Dirty(entity);
            if (entity.Comp.StampState == null && TryComp<AppearanceComponent>(entity, out var appearance))
            {
                entity.Comp.StampState = spriteStampState;
                // Would be nice to be able to display multiple sprites on the paper
                // but most of the existing images overlap
                _appearance.SetData(entity, PaperVisuals.Stamp, entity.Comp.StampState, appearance);
            }
        }
        return true;
    }

    /// <summary>
    ///     Copy any stamp information from one piece of paper to another.
    /// </summary>
    public void CopyStamps(Entity<PaperComponent?> source, Entity<PaperComponent?> target)
    {
        if (!Resolve(source, ref source.Comp) || !Resolve(target, ref target.Comp))
            return;

        target.Comp.StampedBy = new List<StampDisplayInfo>(source.Comp.StampedBy);
        target.Comp.StampState = source.Comp.StampState;
        Dirty(target);

        if (TryComp<AppearanceComponent>(target, out var appearance))
        {
            // delete any stamps if the stamp state is null
            _appearance.SetData(target, PaperVisuals.Stamp, target.Comp.StampState ?? "", appearance);
        }
    }

    public void SetContent(EntityUid entity, string content)
    {
        if (!TryComp<PaperComponent>(entity, out var paper))
            return;
        SetContent((entity, paper), content);
    }

    // Arcane-Start
    /// <summary>
    ///     Rechecks the writing tool and access. Signing uses its own cancellable permission event.
    /// </summary>
    public bool CanWrite(Entity<PaperComponent> paper, EntityUid user, [NotNullWhen(true)] out EntityUid? pen, bool signing = false)
        => CanUseWritingTool(paper, user, out pen) && (!paper.Comp.EditingDisabled || signing) &&
            (paper.Comp.StampedBy.Count == 0 || _tagSystem.HasTag(pen.Value, WriteIgnoreStampsTag));

    private bool CanUseWritingTool(Entity<PaperComponent> paper, EntityUid user, [NotNullWhen(true)] out EntityUid? pen)
    {
        var toolQuery = ResolveWritingTool(paper, user, _hands.GetActiveItem(user));
        pen = toolQuery.Tool;
        return pen is { } tool && _tagSystem.HasTag(tool, WriteTag) &&
            _blocker.CanInteract(user, paper.Owner) && _interaction.IsAccessible(user, toolQuery.InteractionTarget) &&
            _interaction.InRangeUnobstructed(user, toolQuery.InteractionTarget) && CanMutatePaper(paper);
    }

    private PaperWritingToolEvent ResolveWritingTool(Entity<PaperComponent> paper, EntityUid user, EntityUid? candidate)
    {
        var query = new PaperWritingToolEvent(user, candidate, paper.Owner);
        RaiseLocalEvent(paper, ref query);
        return query;
    }

    private bool CanMutatePaper(EntityUid paper)
    {
        var attempt = new PaperMutationAttemptEvent();
        RaiseLocalEvent(paper, ref attempt);
        return !attempt.Cancelled;
    }
    // Arcane-End

    public void SetContent(Entity<PaperComponent> entity, string content,
        EntityUid? user = null) // Trauma
    {
        // Arcane-Start
        if (entity.Comp.Content != content)
            entity.Comp.ContentRevision++;
        // Arcane-End
        entity.Comp.Content = content;
        Dirty(entity);
        UpdateUserInterface(entity);
        // <Trauma>
        var ev = new PaperWrittenEvent(user, content);
        RaiseLocalEvent(entity, ref ev);
        // </Trauma>

        if (!TryComp<AppearanceComponent>(entity, out var appearance))
            return;

        var status = string.IsNullOrWhiteSpace(content)
            ? PaperStatus.Blank
            : PaperStatus.Written;

        _appearance.SetData(entity, PaperVisuals.Status, status, appearance);
    }

    public void UpdateUserInterface(Entity<PaperComponent> entity) // Trauma - made public
    {
        _uiSystem.SetUiState(entity.Owner, PaperUiKey.Key, new PaperBoundUserInterfaceState(entity.Comp.Content, entity.Comp.StampedBy, contentRevision: entity.Comp.ContentRevision)); // Arcane-Edit: Publish shared text, stamps and version without a viewer mode
    }
}

/// <summary>
/// Event fired when using a pen on paper, opening the UI.
/// </summary>
[ByRefEvent]
public record struct PaperWriteEvent(EntityUid User, EntityUid Paper);

/// <summary>
/// Cancellable event for attempting to write on a piece of paper.
/// </summary>
/// <param name="paper">The paper that the writing will take place on.</param>
[ByRefEvent]
public record struct PaperWriteAttemptEvent(EntityUid Paper, string? FailReason = null, bool Cancelled = false);

// Arcane-Start
/// <summary>A new imprint was added through the paper system.</summary>
[ByRefEvent]
public readonly record struct PaperStampAppliedEvent(EntityUid? User = null);

/// <summary>
/// Lets a paper holder veto player edits, signatures and imprints for the current placement.
/// Raised on the affected paper, separately from actor-side writing restrictions.
/// </summary>
[ByRefEvent]
public record struct PaperMutationAttemptEvent(bool Cancelled = false);
// Arcane-End
