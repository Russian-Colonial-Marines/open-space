using Content.Server.Atmos.Rotting;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Humanoid;

namespace Content.Arcane.Server.Cleaning;

public sealed partial class DeleteOnRottenSystem : EntitySystem
{
    [Dependency] private SharedRottingSystem _rotting = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RottingComponent, IsRottingEvent>(OnIsRotting, after: [typeof(RottingSystem)]);
    }

    private void OnIsRotting(Entity<RottingComponent> ent, ref IsRottingEvent args)
    {
        // A scheduled rot transformation owns the entity's cleanup.
        if (args.Handled || HasComp<HumanoidProfileComponent>(ent) || HasComp<RotIntoComponent>(ent))
            return;
        var (elapsed, deleteAfter) = _rotting.GetRottingProgress(ent);
        if (deleteAfter > TimeSpan.Zero && elapsed > deleteAfter)
            QueueDel(ent);
    }
}
