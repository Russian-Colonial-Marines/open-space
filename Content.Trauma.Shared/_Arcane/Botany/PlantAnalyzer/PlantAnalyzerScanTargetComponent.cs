namespace Content.Trauma.Shared.Botany.PlantAnalyzer;

/// <summary>
/// Server-side links to analyzers whose last scan references this entity.
/// </summary>
[RegisterComponent]
public sealed partial class PlantAnalyzerScanTargetComponent : Component
{
    [ViewVariables]
    public readonly HashSet<EntityUid> Analyzers = [];
}
