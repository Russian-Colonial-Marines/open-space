// <Trauma>
using Content.Medical.Common.Body;
// </Trauma>
using System.Linq;
using Content.Client.DisplacementMap;
using Content.Shared.Body;
using Content.Shared.CCVar;
using Content.Shared.DisplacementMap;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Humanoid;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
// Arcane-Start
using Content.Arcane.Common.Humanoid;
using Content.Client.Humanoid;
// Arcane-End

namespace Content.Client.Body;

public sealed partial class VisualBodySystem : SharedVisualBodySystem
{
    [Dependency] private BodySystem _body = default!; // Arcane
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private DisplacementMapSystem _displacement = default!;
    [Dependency] private MarkingManager _marking = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VisualOrganComponent, OrganGotInsertedEvent>(OnOrganGotInserted);
        SubscribeLocalEvent<VisualOrganComponent, OrganGotRemovedEvent>(OnOrganGotRemoved);
        SubscribeLocalEvent<VisualOrganComponent, AfterAutoHandleStateEvent>(OnOrganState);

        SubscribeLocalEvent<VisualOrganMarkingsComponent, OrganGotInsertedEvent>(OnMarkingsGotInserted);
        SubscribeLocalEvent<VisualOrganMarkingsComponent, OrganGotRemovedEvent>(OnMarkingsGotRemoved);
        SubscribeLocalEvent<VisualOrganMarkingsComponent, AfterAutoHandleStateEvent>(OnMarkingsState);

        SubscribeLocalEvent<VisualOrganMarkingsComponent, BodyRelayedEvent<HumanoidLayerVisibilityChangedEvent>>(OnMarkingsChangedVisibility);

        Subs.CVar(_cfg, CCVars.AccessibilityClientCensorNudity, OnCensorshipChanged, true);
        Subs.CVar(_cfg, CCVars.AccessibilityServerCensorNudity, OnCensorshipChanged, true);
    }

    private void OnCensorshipChanged(bool value)
    {
        var query = AllEntityQuery<OrganComponent, VisualOrganMarkingsComponent>();
        while (query.MoveNext(out var ent, out var organComp, out var markingsComp))
        {
            if (organComp.Body is not { } body)
                continue;

            RemoveMarkings((ent, markingsComp), body, notify: false); // Arcane-Edit: default notification > notify: false
            ApplyMarkings((ent, markingsComp), body);
        }
    }

    private void OnOrganGotInserted(Entity<VisualOrganComponent> ent, ref OrganGotInsertedEvent args)
    {
        ApplyVisual(ent, args.Target);
    }

    private void OnOrganGotRemoved(Entity<VisualOrganComponent> ent, ref OrganGotRemovedEvent args)
    {
        RemoveVisual(ent, args.Target);
    }

    private void OnOrganState(Entity<VisualOrganComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (Comp<OrganComponent>(ent).Body is not { } body)
            return;

        RemoveVisual(ent, body);
        ApplyVisual(ent, body);
    }

    private void ApplyVisual(Entity<VisualOrganComponent> ent, EntityUid target)
    {
        if (!_sprite.LayerMapTryGet(target, ent.Comp.Layer, out var index, false)) // Trauma - don't log for missing layers
            return;

        SetOrganBaseSprite(ent, target, index); // Arcane-Edit: LayerSetData(...) > SetOrganBaseSprite(...)

        var displacement = ent.Comp.Displacement;
        if (displacement != null && ProtoMan.Resolve(displacement, out var displacementProto))
        {
            _displacement.TryAddDisplacement(displacementProto.Displacement,
                (target, Comp<SpriteComponent>(target)),
                index,
                ent.Comp.Layer,
                out _);
        }

        if (displacement == null)
        {
            _displacement.EnsureDisplacementIsNotOnSprite((target, Comp<SpriteComponent>(target)), ent.Comp.Layer);
        }

        RaiseLayersChanged(target); // Arcane
    }

    private void RemoveVisual(Entity<VisualOrganComponent> ent, EntityUid target)
    {
        // <Trauma> - removed parts have their body's skin colour. not enabled for eyes yet until it supports an iris layer
        if (ent.Comp.Data.Color is {} color && !HasComp<InternalChildOrganComponent>(ent))
            _sprite.SetColor(ent.Owner, color);
        // </Trauma>
        if (!_sprite.LayerMapTryGet(target, ent.Comp.Layer, out var index, false)) // Trauma - don't log for missing layers
            return;

        _sprite.LayerSetRsiState(target, index, RSI.StateId.Invalid);

        _displacement.EnsureDisplacementIsNotOnSprite((target, Comp<SpriteComponent>(target)), ent.Comp.Layer);
        RaiseLayersChanged(target); // Arcane
    }

    private void OnMarkingsGotInserted(Entity<VisualOrganMarkingsComponent> ent, ref OrganGotInsertedEvent args)
    {
        ApplyMarkings(ent, args.Target.Owner); // Trauma - .Owner
        // Arcane-Start
        RefreshDependentFootMarkings(args.Target.Owner, args.Organ.Category);
        RefreshOrganBoundMarkings(args.Target.Owner, args.Organ.Category);
        // Arcane-End
    }

    private void OnMarkingsGotRemoved(Entity<VisualOrganMarkingsComponent> ent, ref OrganGotRemovedEvent args)
    {
        RemoveMarkings(ent, args.Target.Owner); // Trauma - .Owner
        // Arcane-Start
        RefreshDependentFootMarkings(args.Target.Owner, args.Organ.Category);
        RefreshOrganBoundMarkings(args.Target.Owner, args.Organ.Category);
        // Arcane-End
    }

    // Arcane-Start: Multi-organ patterns keep their selection and color on the parent marking.
    private void RefreshOrganBoundMarkings(EntityUid body, ProtoId<OrganCategoryPrototype>? changed, EntityUid? skip = null)
    {
        if (changed is not { } category || TerminatingOrDeleted(body))
            return;

        foreach (var source in _body.EnumerateOrgans<VisualOrganMarkingsComponent>(body))
        {
            if (source.Owner == skip)
                continue;

            if (!source.Comp2.Markings.Values.SelectMany(list => list)
                    .Any(marking => _marking.TryGetMarking(marking, out var proto) && proto.RequiredOrgan == category))
                continue;

            RemoveMarkings((source.Owner, source.Comp2), body, notify: false);
            ApplyMarkings((source.Owner, source.Comp2), body);
        }
    }

    private bool OrganMatchesMarking(EntityUid body, ProtoId<OrganCategoryPrototype> category, OrganMarkingData source)
        => _body.GetOrgan(body, category) is { } organ
            && TryComp<VisualOrganMarkingsComponent>(organ, out var markings)
            && markings.MarkingData.Group == source.Group;
    // Arcane-End

    private void OnMarkingsState(Entity<VisualOrganMarkingsComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (Comp<OrganComponent>(ent).Body is not { } body)
            return;

        RemoveMarkings(ent, body, notify: false); // Arcane-Edit: default notification > notify: false
        ApplyMarkings(ent, body);
        // Arcane-Start
        var category = Comp<OrganComponent>(ent).Category;
        RefreshDependentFootMarkings(body, category);
        RefreshOrganBoundMarkings(body, category, ent.Owner);
        // Arcane-End
    }

    protected override void SetOrganColor(Entity<VisualOrganComponent> ent, Color color)
    {
        base.SetOrganColor(ent, color);

        if (Comp<OrganComponent>(ent).Body is not { } body)
            return;

        ApplyVisual(ent, body);
    }

    // Trauma - made public
    public override void SetOrganMarkings(Entity<VisualOrganMarkingsComponent> ent, Dictionary<HumanoidVisualLayers, List<Marking>> markings, Dictionary<HumanoidVisualLayers, DisplacementData> displacement)
    {
        base.SetOrganMarkings(ent, markings, displacement);

        if (Comp<OrganComponent>(ent).Body is not { } body)
            return;

        RemoveMarkings(ent, body, notify: false); // Arcane-Edit: default notification > notify: false
        ApplyMarkings(ent, body);
        RefreshDependentFootMarkings(body, Comp<OrganComponent>(ent).Category); // Arcane
    }

    // Arcane-Start: Keep mixed straight/digitigrade demon foot sprites aligned with their leg shape.
    private void RefreshDependentFootMarkings(EntityUid body, ProtoId<OrganCategoryPrototype>? changedCategory)
    {
        if (TerminatingOrDeleted(body) ||
            DemonHoofGauze.GetDependentFootCategory(changedCategory) is not { } footCategory ||
            _body.GetOrgan(body, footCategory) is not { } foot ||
            !TryComp<VisualOrganMarkingsComponent>(foot, out var footMarkings) ||
            !DemonHoofGauze.HasLegDependentFoot(footMarkings))
            return;

        RemoveMarkings((foot, footMarkings), body, notify: false);
        ApplyMarkings((foot, footMarkings), body);
    }

    private SpriteSpecifier.Rsi ResolveDemonFootSprite(EntityUid body, ProtoId<MarkingPrototype> markingId, SpriteSpecifier.Rsi rsi)
    {
        if (!DemonHoofGauze.IsLegDependentFoot(markingId))
            return rsi;

        var state = DemonHoofGauze.ResolveFootState(markingId, category =>
            _body.GetOrgan(body, category) is { } organ && TryComp<VisualOrganMarkingsComponent>(organ, out var markings)
                ? markings
                : null);

        return state == null ? rsi : new SpriteSpecifier.Rsi(rsi.RsiPath, state);
    }
    // Arcane-End

    protected override void SetOrganAppearance(Entity<VisualOrganComponent> ent, PrototypeLayerData data, ProtoId<DisplacementDataPrototype>? displacement)
    {
        base.SetOrganAppearance(ent, data, displacement);

        if (Comp<OrganComponent>(ent).Body is not { } body)
            return;

        ApplyVisual(ent, body);
    }

    private IEnumerable<Marking> AllMarkings(Entity<VisualOrganMarkingsComponent> ent)
    {
        foreach (var markings in ent.Comp.Markings.Values)
        {
            foreach (var marking in markings)
            {
                yield return marking;
            }
        }

        var censorNudity = _cfg.GetCVar(CCVars.AccessibilityClientCensorNudity) || _cfg.GetCVar(CCVars.AccessibilityServerCensorNudity);
        if (!censorNudity)
            yield break;

        var group = ProtoMan.Index(ent.Comp.MarkingData.Group);
        foreach (var layer in ent.Comp.MarkingData.Layers)
        {
            if (!group.Limits.TryGetValue(layer, out var layerLimits))
                continue;

            if (layerLimits.NudityDefault.Count < 1)
                continue;

            var markings = ent.Comp.Markings.GetValueOrDefault(layer) ?? [];
            if (markings.Any(marking => _marking.TryGetMarking(marking, out var proto) && proto.BodyPart == layer))
                continue;

            foreach (var marking in layerLimits.NudityDefault)
            {
                yield return new(marking, 1);
            }
        }
    }

    private void ApplyMarkings(Entity<VisualOrganMarkingsComponent> ent, Entity<SpriteComponent?> target)
    {
        if (!Resolve(target, ref target.Comp, false)) // Trauma - no shit test fails
            return;

        var applied = new List<Marking>();
        // Arcane-Start
        if (TryComp<VisualOrganComponent>(ent.Owner, out var visual) && visual.MarkingReplacesBase &&
            _sprite.LayerMapTryGet(target, visual.Layer, out var baseIndex, false))
            SetOrganBaseSprite((ent.Owner, visual), target.Owner, baseIndex, ent.Comp);
        // Arcane-End

        // Arcane-Start
        var markings = AllMarkings(ent);
        if (ent.Comp.ShapeLayer is { } shapeLayer)
        {
            // Every insertion at the same anchor goes immediately above it. Insert the shape
            // last so it stays above the physical anchor (used by the tail), but below decorations.
            markings = markings.OrderBy(marking =>
                _marking.TryGetMarking(marking, out var markingProto) && markingProto.BodyPart == shapeLayer);
        }
        // Arcane-End
        foreach (var marking in markings) // Arcane-Edit: AllMarkings(ent) > markings
        {
            // Arcane-Start: Incompatible ankle wraps stay in the profile but do not draw over hooves.
            if (DemonHoofGauze.IsHidden(marking.MarkingId, ent.Comp.Markings))
                continue;
            // Arcane-End

            if (!_marking.TryGetMarking(marking, out var proto))
                continue;

            // Arcane-Start: Each fragment follows its own limb, not the parent marking's torso.
            if (proto.RequiredOrgan is { } organ && !OrganMatchesMarking(target, organ, ent.Comp.MarkingData))
                continue;
            // Arcane-End

            // Arcane-Start
            var isShape = proto.BodyPart == ent.Comp.ShapeLayer;
            var drawLayer = isShape ? Comp<VisualOrganComponent>(ent).Layer : proto.BodyPart;
            // Arcane-End
            if (!_sprite.LayerMapTryGet(target, drawLayer, out var index, true) // Arcane-Edit: proto.BodyPart > drawLayer
                || !_sprite.TryGetLayer(target, index, out var bodypartLayer, true))
                continue;

            // Arcane-Start
            if (!isShape && proto.RenderAfter is { } anchor && _sprite.LayerMapTryGet(target, anchor, out var renderIndex, false))
                index = renderIndex;
            // Arcane-End

            ent.Comp.MarkingsDisplacement.TryGetValue(proto.BodyPart, out var displacement);

            var numDisplacements = 0;
            for (var i = 0; i < proto.Sprites.Count; i++)
            {
                var sprite = proto.Sprites[i];

                DebugTools.Assert(sprite is SpriteSpecifier.Rsi);
                if (sprite is not SpriteSpecifier.Rsi rsi)
                    continue;

                var layerId = $"{proto.ID}-{rsi.RsiState}";
                var renderRsi = ResolveDemonFootSprite(target.Owner, proto.ID, rsi); // Arcane

                if (!_sprite.LayerMapTryGet(target, layerId, out var spriteLayer, false))
                {
                    // Having three separate indices and a magic +1 is cursed, but:
                    // - index refers to the layer the marking is anchored to // Arcane-Edit: organ index > layer index
                    // - i is the current sprite of the marking that is being applied
                    // - numDisplacements tracks how many displacements have been applied, and is
                    //   an additional offset to ensure that the order of the base sprites is correct
                    //   after inserting a displacement layer
                    // - The +1 ensures that markings render on top of the base organ
                    spriteLayer = _sprite.AddLayer(target, renderRsi, index + i + numDisplacements + 1); // Arcane-Edit: sprite > renderRsi
                    _sprite.LayerMapSet(target, layerId, spriteLayer);
                    _sprite.LayerSetSprite(target, spriteLayer, renderRsi); // Arcane-Edit: rsi > renderRsi
                    _sprite.LayerSetVisible(target, spriteLayer, bodypartLayer.Visible);
                }

                if (marking.MarkingColors is not null && i < marking.MarkingColors.Count)
                    _sprite.LayerSetColor(target, spriteLayer, marking.MarkingColors[i]);
                else
                    _sprite.LayerSetColor(target, spriteLayer, Color.White);

                if (displacement != null && proto.CanBeDisplaced)
                {
                    _displacement.TryAddDisplacement(
                        displacement,
                        (target, target.Comp),
                        // Similar logic as above, but this makes the displacement layer go below the
                        // original sprite. So it should be all the displacements, then all the sprite layers on top
                        index + i + 1,
                        layerId,
                        out _
                    );
                    numDisplacements++;
                }

                if (proto.Shaders is not null &&
                    proto.Shaders.TryGetValue(rsi.RsiState, out var shader))
                {
                    // TODO: fix this when LayerSetShader is moved out of component
                    target.Comp.LayerSetShader(index + i + 1 + numDisplacements, shader);
                }
                // Arcane-Start: Marking gradients and pixel paint
                if (MarkingPixelPaint.Supports(proto.BodyPart) || proto.WingTipGradient)
                {
                    var paint = MarkingPixelPaint.Supports(proto) ? marking.PixelPaint : null;
                    var gradient = proto.WingTipGradient ? MarkingGradientKind.WingTips :
                        proto.BodyPart == HumanoidVisualLayers.Hair ? MarkingGradientKind.Hair : MarkingGradientKind.None;
                    var markingLayer = new MarkingLayerAppliedEvent(layerId, rsi, gradient, paint);
                    RaiseLocalEvent(target.Owner, ref markingLayer);
                }
                // Arcane-End
            }

            applied.Add(marking);
        }
        ent.Comp.AppliedMarkings = applied;
        RaiseLayersChanged(target.Owner); // Arcane
    }

    private void RemoveMarkings(Entity<VisualOrganMarkingsComponent> ent, Entity<SpriteComponent?> target, bool notify = true) // Arcane-Edit: fixed notification > optional notification
    {
        if (!Resolve(target, ref target.Comp, false)) // Trauma - no shit test fails
            return;

        foreach (var marking in ent.Comp.AppliedMarkings)
        {
            if (!_marking.TryGetMarking(marking, out var proto))
                continue;

            foreach (var sprite in proto.Sprites)
            {
                DebugTools.Assert(sprite is SpriteSpecifier.Rsi);
                if (sprite is not SpriteSpecifier.Rsi rsi)
                    continue;

                var layerId = $"{proto.ID}-{rsi.RsiState}";

                // If this marking is one that can be displaced, we need to remove the displacement as well; otherwise
                // altering a marking at runtime can lead to the renderer falling over.
                // The Vulps must be shaved.
                // (https://github.com/space-wizards/space-station-14/issues/40135).
                if (proto.CanBeDisplaced)
                    _displacement.EnsureDisplacementIsNotOnSprite((target, target.Comp), layerId);

                if (!_sprite.LayerMapTryGet(target, layerId, out var index, false))
                    continue;

                _sprite.LayerMapRemove(target, layerId);
                _sprite.RemoveLayer(target, index);
            }
        }

        // Arcane-Edit-Start
        if (notify)
            RaiseLayersChanged(target.Owner);
        // Arcane-Edit-End
    }

    // Arcane-Start
    private void RaiseLayersChanged(EntityUid body)
    {
        var ev = new VisualBodyLayersChangedEvent();
        RaiseLocalEvent(body, ref ev);
    }
    // Arcane-End

    private void OnMarkingsChangedVisibility(Entity<VisualOrganMarkingsComponent> ent, ref BodyRelayedEvent<HumanoidLayerVisibilityChangedEvent> args)
    {
        if (!ent.Comp.HideableLayers.Contains(args.Args.Layer))
            return;

        // This hurts.
        args.Args = args.Args with { ShouldHide = true };

        foreach (var markings in ent.Comp.Markings.Values)
        {
            foreach (var marking in markings)
            {
                if (!_marking.TryGetMarking(marking, out var proto))
                    continue;

                if (proto.BodyPart != args.Args.Layer && !(ent.Comp.DependentHidingLayers.TryGetValue(args.Args.Layer, out var dependent) && dependent.Contains(proto.BodyPart)))
                    continue;

                foreach (var sprite in proto.Sprites)
                {
                    DebugTools.Assert(sprite is SpriteSpecifier.Rsi);
                    if (sprite is not SpriteSpecifier.Rsi rsi)
                        continue;

                    var layerId = $"{proto.ID}-{rsi.RsiState}";

                    // Not logging, can be called on initialization before the body's sprites are setup!
                    if (!_sprite.LayerMapTryGet(args.Body.Owner, layerId, out var index, logMissing: false))
                        continue;

                    _sprite.LayerSetVisible(args.Body.Owner, index, args.Args.Visible);
                }
            }
        }
    }
}
