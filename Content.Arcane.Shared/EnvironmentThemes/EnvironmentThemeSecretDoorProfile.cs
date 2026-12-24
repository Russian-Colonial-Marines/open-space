namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Wall atlas and neighbor contract used to conceal a secret door.
/// </summary>
[DataDefinition]
public sealed partial class EnvironmentThemeSecretDoorProfile
{
    /// <summary>
    /// Atlas containing the wall's corner states, relative to Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath WallRsi;

    /// <summary>
    /// Prefix of the eight wall corner states.
    /// </summary>
    [DataField(required: true)]
    public string Base = string.Empty;

    /// <summary>
    /// Whether to use legacy corner numbering.
    /// </summary>
    [DataField]
    public bool LegacyFrameOrder;

    /// <summary>
    /// Explicit set of neighboring smoothing keys that the disguise joins.
    /// </summary>
    [DataField(required: true)]
    public HashSet<string> Mask = [];
}
