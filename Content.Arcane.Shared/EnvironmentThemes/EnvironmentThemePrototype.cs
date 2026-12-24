namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Client presentation overrides keyed by native environment atlases.
/// </summary>
[Prototype]
public sealed partial class EnvironmentThemePrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = string.Empty;

    /// <summary>
    /// Localized theme name, resolved only when presented.
    /// </summary>
    [DataField(required: true)]
    public LocId Name;

    /// <summary>
    /// Identifies the native presentation and fallback for unknown theme IDs.
    /// </summary>
    [DataField]
    public bool IsDefault;

    /// <summary>
    /// Whether this environment accepts a separately selected airlock theme.
    /// </summary>
    [DataField]
    public bool AllowsAlternateAirlockThemes;

    /// <summary>
    /// Airlock theme used when no valid alternate is selected.
    /// </summary>
    [DataField(required: true)]
    public ProtoId<AirlockThemePrototype> DefaultAirlockTheme;

    /// <summary>
    /// Stable ordering in theme selectors.
    /// </summary>
    [DataField]
    public int SortOrder;

    /// <summary>
    /// Native atlas mappings; omitted atlases retain their native presentation.
    /// </summary>
    [DataField]
    public List<EnvironmentThemeRule> Rules = [];
}
