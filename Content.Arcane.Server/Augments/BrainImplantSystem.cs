// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Medical.Shared.Cybernetics;
using Content.Shared.Body;
using Content.Shared.Emp;
using Content.Shared.Stunnable;

namespace Content.Arcane.Server.Augments;

public sealed partial class BrainImplantSystem : EntitySystem
{
    [Dependency] private SharedStunSystem _stun = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BrainImplantComponent, EmpPulseEvent>(OnEmp, after: [typeof(CyberneticsSystem)]);
    }

    private void OnEmp(Entity<BrainImplantComponent> ent, ref EmpPulseEvent args)
    {
        if (TryComp<OrganComponent>(ent, out var organ) && organ.Body is {} body)
            _stun.TryUpdateStunDuration(body, ent.Comp.EmpStunDuration);
    }
}
