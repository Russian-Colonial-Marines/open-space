using Content.Shared.Humanoid.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared.Traits;

public sealed partial class TraitCategoryPrototype
{
    [DataField]
    public Dictionary<ProtoId<SpeciesPrototype>, int> MaxTraitPointsBySpecies { get; private set; } = new();

    public int? GetMaxTraitPoints(ProtoId<SpeciesPrototype>? species)
        => species is { } id && MaxTraitPointsBySpecies.TryGetValue(id, out var limit) ? limit : MaxTraitPoints;
}
