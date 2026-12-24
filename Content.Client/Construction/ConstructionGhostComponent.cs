using Content.Shared.Construction.Prototypes;
using Robust.Shared.Prototypes; // Arcane

namespace Content.Client.Construction
{
    [RegisterComponent]
    public sealed partial class ConstructionGhostComponent : Component
    {
        public int GhostId { get; set; }
        [ViewVariables] public ConstructionPrototype? Prototype { get; set; }
        [ViewVariables] public EntProtoId? TargetPrototype { get; set; } // Arcane
    }
}
