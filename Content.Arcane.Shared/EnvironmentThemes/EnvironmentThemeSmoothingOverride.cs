namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Four-corner, eight-state smoothing layout provided by a theme atlas.
/// </summary>
[DataDefinition]
public sealed partial class EnvironmentThemeSmoothingOverride
{
    /// <summary>
    /// State prefix before the corner index.
    /// </summary>
    [DataField(required: true)]
    public string Base = string.Empty;

    /// <summary>
    /// Whether the atlas numbers the two cardinal neighbors in legacy order.
    /// </summary>
    [DataField]
    public bool LegacyFrameOrder;

    /// <summary>
    /// Whether alternate native neighbor keys also join the themed corners.
    /// </summary>
    [DataField]
    public bool MergeAltMask;
}
