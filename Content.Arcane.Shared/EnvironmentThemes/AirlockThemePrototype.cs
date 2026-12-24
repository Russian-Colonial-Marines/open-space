namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Airlock body and effect atlas mappings, selectable independently where the environment permits it.
/// </summary>
[Prototype]
public sealed partial class AirlockThemePrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = string.Empty;

    /// <summary>
    /// Localized airlock theme name.
    /// </summary>
    [DataField(required: true)]
    public LocId Name;

    /// <summary>
    /// Whether this pack may be selected as an alternate airlock theme.
    /// </summary>
    [DataField]
    public bool SelectableAsAlternate;

    /// <summary>
    /// Stable ordering in airlock theme selectors.
    /// </summary>
    [DataField]
    public int SortOrder;

    /// <summary>
    /// Body atlas mappings and their effect-layer policy.
    /// </summary>
    [DataField]
    public List<AirlockThemeRule> AirlockRules = [];
}
