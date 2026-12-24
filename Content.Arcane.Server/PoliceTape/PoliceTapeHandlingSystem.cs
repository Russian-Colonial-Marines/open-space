using System.Linq;
using Content.Arcane.Shared.PoliceTape;
using Content.Shared.ActionBlocker;
using Content.Shared.Doors.Components;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Shared.Map;

namespace Content.Arcane.Server.PoliceTape;

public sealed partial class PoliceTapeHandlingSystem : EntitySystem
{
    private static readonly EntProtoId Airlock = "Airlock";
    private static readonly EntProtoId Strip = "ArcanePoliceTapeStrip";
    private static readonly EntProtoId Visual = "ArcanePoliceTapeDoorVisual";
    private static readonly Color NeutralTapeInk = Color.FromHex("#4E5563");

    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedStackSystem _stacks = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PoliceTapeRollComponent, AfterInteractEvent>(OnRollUsed);
        SubscribeLocalEvent<PoliceTapeAttachedComponent, InteractUsingEvent>(OnStampUsed);
        SubscribeLocalEvent<PoliceTapeAttachedComponent, GetVerbsEvent<AlternativeVerb>>(OnVerbs);
        SubscribeLocalEvent<PoliceTapeAttachedComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<PoliceTapeAttachedComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PoliceTapeAttachedComponent, ComponentShutdown>(OnShutdown);
    }

    private bool CanReach(EntityUid user, EntityUid target)
        => !TerminatingOrDeleted(user) && !TerminatingOrDeleted(target) &&
           _blocker.CanInteract(user, target) && _interaction.InRangeAndAccessible(user, target);

    private bool IsRegularAirlock(EntityUid target)
        => HasComp<AirlockComponent>(target) && Prototype(target) is { } prototype &&
           ProtoMan.EnumerateParents(prototype, includeSelf: true).Any(parent => parent.ID == Airlock.Id);

    private void OnRollUsed(Entity<PoliceTapeRollComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            !CanReach(args.User, target) || _hands.GetActiveItem(args.User) != ent.Owner ||
            !IsRegularAirlock(target) || !TryComp<DoorComponent>(target, out var door) ||
            door.State != DoorState.Closed || HasComp<PoliceTapeAttachedComponent>(target))
            return;

        if (!_stacks.TryUse(ent.Owner, 1))
            return;

        args.Handled = true;
        var tape = AddComp<PoliceTapeAttachedComponent>(target);
        tape.Visual = SpawnAttachedTo(Visual, new EntityCoordinates(target, Vector2.Zero));
    }

    private void OnStampUsed(Entity<PoliceTapeAttachedComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !CanReach(args.User, ent.Owner) || _hands.GetActiveItem(args.User) != args.Used ||
            !TryComp<StampComponent>(args.Used, out var stamp) || string.IsNullOrWhiteSpace(stamp.StampedName))
            return;

        args.Handled = true;
        if (ent.Comp.StampName != null)
            return;

        ent.Comp.StampName = stamp.StampedName;
        ent.Comp.StampColor = stamp.StampedColor.A <= 0f
            ? NeutralTapeInk
            : stamp.StampedColor;
        ApplyStampAppearance(ent.Comp);
    }

    private void OnMapInit(Entity<PoliceTapeAttachedComponent> ent, ref MapInitEvent args)
        => ApplyStampAppearance(ent.Comp);

    private void ApplyStampAppearance(PoliceTapeAttachedComponent tape)
    {
        if (tape.StampName != null && tape.Visual is { } visual)
            _appearance.SetData(visual, PoliceTapeVisuals.StampColor, tape.StampColor);
    }

    private void OnVerbs(Entity<PoliceTapeAttachedComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        var user = args.User;
        // A stale menu must not remove a replacement strip, or return the same strip twice.
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("police-tape-tear"),
            Act = () => TryTear(ent, user),
            Priority = 5,
        });
    }

    private void TryTear(Entity<PoliceTapeAttachedComponent> ent, EntityUid user)
    {
        if (!CanReach(user, ent.Owner) || !TryComp<PoliceTapeAttachedComponent>(ent.Owner, out var current) ||
            !ReferenceEquals(current, ent.Comp))
            return;

        RemComp<PoliceTapeAttachedComponent>(ent.Owner);
        var strip = Spawn(Strip, Transform(ent.Owner).Coordinates);
        _hands.PickupOrDrop(user, strip, dropNear: true);
    }

    private void OnExamined(Entity<PoliceTapeAttachedComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        args.PushText(Loc.GetString("police-tape-examine"));
        if (ent.Comp.StampName is { } key)
        {
            var name = Loc.TryGetString(key, out var localized) ? localized : key;
            args.PushText(Loc.GetString("police-tape-examine-stamped", ("stamp", name)));
        }
    }

    private void OnShutdown(Entity<PoliceTapeAttachedComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Visual is { } visual && !TerminatingOrDeleted(visual))
            QueueDel(visual);
    }
}
