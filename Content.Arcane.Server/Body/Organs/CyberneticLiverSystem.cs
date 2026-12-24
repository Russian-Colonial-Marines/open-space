using Content.Medical.Common.Body;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Trauma.Common.Reagents;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Body.Organs;

public sealed partial class CyberneticLiverSystem : EntitySystem
{
    private static readonly ProtoId<ReagentGroupPrototype> Toxins = "Toxins";

    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<CyberneticLiverComponent, EnabledOrganComponent, OrganComponent>();
        while (query.MoveNext(out _, out var liver, out _, out var organ))
        {
            if (_timing.CurTime < liver.NextUpdate)
                continue;

            liver.NextUpdate = _timing.CurTime + liver.UpdateInterval;
            if (organ.Body is not { } body || !TryComp<BloodstreamComponent>(body, out var bloodstream)
                || !_solutions.TryGetSolution(body, bloodstream.BloodSolutionName, out var solution, out var chemicals))
                continue;

            var total = FixedPoint2.Zero;
            foreach (var reagent in chemicals.Contents)
            {
                if (IsPoison(reagent))
                    total += reagent.Quantity;
            }

            if (total <= 0 || total > liver.Tolerance)
                continue;

            for (var i = chemicals.Contents.Count - 1; i >= 0; i--)
            {
                var reagent = chemicals.Contents[i];
                if (IsPoison(reagent))
                    _solutions.RemoveReagent(solution.Value, reagent);
            }
        }
    }

    private bool IsPoison(ReagentQuantity reagent)
    {
        return _prototypes.Index<ReagentPrototype>(reagent.Reagent.Prototype).Group == Toxins;
    }
}
