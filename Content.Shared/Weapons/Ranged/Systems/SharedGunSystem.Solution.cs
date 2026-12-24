using Content.Shared.Chemistry.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Content.Shared.Vapor; // Arcane

namespace Content.Shared.Weapons.Ranged.Systems;

public partial class SharedGunSystem
{
    protected virtual void InitializeSolution()
    {
        SubscribeLocalEvent<SolutionAmmoProviderComponent, TakeAmmoEvent>(OnSolutionTakeAmmo);
        SubscribeLocalEvent<SolutionAmmoProviderComponent, GetAmmoCountEvent>(OnSolutionAmmoCount);
    }

    private void OnSolutionTakeAmmo(Entity<SolutionAmmoProviderComponent> ent, ref TakeAmmoEvent args)
    {
        var shots = Math.Min(args.Shots, ent.Comp.Shots);

        // Don't dirty if it's an empty fire.
        if (shots == 0)
            return;

        for (var i = 0; i < shots; i++)
        {
            args.Ammo.Add(GetSolutionShot(ent, args.Coordinates));
            ent.Comp.Shots--;
        }

        // Arcane-Edit-Start: Transfer one dose per liquid projectile without changing fuel-only consumption.
        if (_solution.TryGetSolution(ent.Owner, ent.Comp.SolutionId, out var source))
        {
            for (var i = args.Ammo.Count - shots; i < args.Ammo.Count; i++)
            {
                if (args.Ammo[i].Entity is not { } shot || !_solution.TryGetSolution(shot, "vapor", out var vapor))
                {
                    _solution.RemoveEachReagent(source.Value, ent.Comp.FireCost);
                    break;
                }

                if (!_solution.TryTransferSolution(vapor.Value, source.Value.Comp.Solution, ent.Comp.FireCost))
                    continue;

                _solution.UpdateChemicals(source.Value);
                if (TryComp<AppearanceComponent>(shot, out var appearance))
                    Appearance.SetData(shot, VaporVisuals.Color, vapor.Value.Comp.Solution.GetColor(ProtoMan).WithAlpha(1f), appearance);
            }
        }
        // Arcane-Edit-End

        UpdateSolutionShots(ent);
        UpdateSolutionAppearance(ent);
    }

    private void OnSolutionAmmoCount(Entity<SolutionAmmoProviderComponent> ent, ref GetAmmoCountEvent args)
    {
        args.Count = ent.Comp.Shots;
        args.Capacity = ent.Comp.MaxShots;
    }

    protected virtual void UpdateSolutionShots(Entity<SolutionAmmoProviderComponent> ent, Solution? solution = null) { }

    protected virtual (EntityUid Entity, IShootable) GetSolutionShot(Entity<SolutionAmmoProviderComponent> ent, EntityCoordinates position)
    {
        var shot = PredictedSpawnAtPosition(ent.Comp.Prototype, position); // Trauma - predict this shit
        return (shot, EnsureShootable(shot));
    }

    protected void UpdateSolutionAppearance(Entity<SolutionAmmoProviderComponent> ent)
    {
        if (!Timing.IsFirstTimePredicted) return; // Trauma - fix visual mispredict
        if (!TryComp<AppearanceComponent>(ent, out var appearance))
            return;

        Appearance.SetData(ent, AmmoVisuals.HasAmmo, ent.Comp.Shots != 0, appearance);
        Appearance.SetData(ent, AmmoVisuals.IsFull, ent.Comp.Shots == ent.Comp.MaxShots, appearance);
        Appearance.SetData(ent, AmmoVisuals.AmmoCount, ent.Comp.Shots, appearance);
        Appearance.SetData(ent, AmmoVisuals.AmmoMax, ent.Comp.MaxShots, appearance);
    }
}
