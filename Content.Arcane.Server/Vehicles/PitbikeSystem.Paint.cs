using Content.Arcane.Shared.Vehicles;
using Content.Server.Charges;
using Content.Shared.Charges.Components;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.SprayPainter.Components;
using Content.Trauma.Shared.Paint;
using Robust.Server.Audio;

namespace Content.Arcane.Server.Vehicles;

public sealed partial class PitbikeSystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private ChargesSystem _charges = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private PaintSystem _paint = default!;

    private void InitializePaint()
    {
        SubscribeLocalEvent<PitbikeComponent, InteractUsingEvent>(OnPaintInteract);
        SubscribeLocalEvent<SprayPainterComponent, PitbikePaintDoAfterEvent>(OnPaintDoAfter);
    }

    private void OnPaintInteract(Entity<PitbikeComponent> bike, ref InteractUsingEvent args)
    {
        if (args.Handled
            || !TryComp<SprayPainterComponent>(args.Used, out var painter)
            || !painter.ColorPalette.TryGetValue(painter.PickedColor, out var color))
            return;

        args.Handled = true;
        if (TryComp<LimitedChargesComponent>(args.Used, out var charges)
            && _charges.GetCurrentCharges((args.Used, charges)) < painter.PipeChargeCost)
        {
            _popup.PopupEntity(Loc.GetString("spray-painter-interact-no-charges"), args.Used, args.User);
            return;
        }

        var paint = new DoAfterArgs(EntityManager,
            args.User,
            painter.PipeSprayTime,
            new PitbikePaintDoAfterEvent(color),
            args.Used,
            target: bike.Owner,
            used: args.Used)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        };
        _doAfter.TryStartDoAfter(paint);
    }

    private void OnPaintDoAfter(Entity<SprayPainterComponent> painter, ref PitbikePaintDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Target is not { } target
            || !HasComp<PitbikeComponent>(target)
            || !_actionBlocker.CanInteract(args.User, target)
            || !_interaction.InRangeUnobstructed(args.User, target))
            return;

        if (TryComp<LimitedChargesComponent>(painter, out var charges)
            && !_charges.TryUseCharges((painter, charges), painter.Comp.PipeChargeCost))
            return;

        _paint.Paint(target, args.Color);
        _audio.PlayPvs(painter.Comp.SpraySound, painter);
        args.Handled = true;
    }
}
