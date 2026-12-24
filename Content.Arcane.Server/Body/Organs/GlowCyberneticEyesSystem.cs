using System.Numerics;
using Content.Medical.Common.Body;
using Content.Shared.Actions;
using Content.Shared.Body;
using Content.Shared.Humanoid;
using Content.Shared.Toggleable;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Body.Organs;

public sealed partial class GlowCyberneticEyesSystem : EntitySystem
{
    private static readonly EntProtoId BeamPrototype = "GlowCyberneticEyesBeam";

    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private SharedPointLightSystem _light = default!;
    [Dependency] private HumanoidProfileSystem _profiles = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GlowCyberneticEyesComponent, OrganEnabledEvent>(OnEnabled);
        SubscribeLocalEvent<GlowCyberneticEyesComponent, OrganDisabledEvent>(OnDisabled);
        SubscribeLocalEvent<GlowCyberneticEyesComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<GlowCyberneticEyesComponent, ToggleActionEvent>(OnToggle);
    }

    private void OnEnabled(Entity<GlowCyberneticEyesComponent> ent, ref OrganEnabledEvent args)
        => _actions.AddAction(args.Body, ref ent.Comp.Action, ent.Comp.ToggleAction, ent);

    private void OnDisabled(Entity<GlowCyberneticEyesComponent> ent, ref OrganDisabledEvent args)
        => RemoveLight(ent.Comp);

    private void OnShutdown(Entity<GlowCyberneticEyesComponent> ent, ref ComponentShutdown args)
        => RemoveLight(ent.Comp);

    private void RemoveLight(GlowCyberneticEyesComponent eyes)
    {
        if (eyes.Lamp is { } lamp)
            QueueDel(lamp);
        eyes.Lamp = null;
        _actions.RemoveAction(eyes.Action);
        eyes.Action = null;
    }

    private void OnToggle(Entity<GlowCyberneticEyesComponent> ent, ref ToggleActionEvent args)
    {
        if (args.Handled || !HasComp<EnabledOrganComponent>(ent) || _body.GetBody(ent) != args.Performer)
            return;

        args.Handled = true;
        if (ent.Comp.Lamp is { } existing)
        {
            QueueDel(existing);
            ent.Comp.Lamp = null;
            _actions.SetToggled(ent.Comp.Action, false);
            return;
        }

        // Do not overwrite another source of light attached to the wearer.
        var lamp = SpawnAttachedTo(BeamPrototype, new EntityCoordinates(args.Performer, Vector2.Zero));
        ent.Comp.Lamp = lamp;
        var light = _light.EnsureLight(lamp);
        _light.SetRadius(lamp, ent.Comp.Radius, light);
        _light.SetEnergy(lamp, ent.Comp.Energy, light);
        _light.SetColor(lamp, _profiles.GetEyeColor(args.Performer) ?? Color.White, light);
        _light.SetEnabled(lamp, true, light);
        _actions.SetToggled(ent.Comp.Action, true);
    }
}
