namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Presentation of a native environment atlas, optionally restricted to prototype roots.
/// </summary>
[DataDefinition]
public sealed partial class EnvironmentThemeRule
{
    /// <summary>
    /// Optional prototype roots for historical variants sharing one native atlas.
    /// </summary>
    [DataField]
    public HashSet<EntProtoId> Prototypes = [];

    /// <summary>
    /// Native atlas path relative to Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath SourceRsi;

    /// <summary>
    /// Replacement atlas path relative to Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath TargetRsi;

    /// <summary>
    /// Optional smoothing layout; null preserves the native definitions.
    /// </summary>
    [DataField]
    public EnvironmentThemeSmoothingOverride? Smoothing;

    /// <summary>
    /// Optional replacement icon state for previews that use IconComponent.
    /// </summary>
    [DataField]
    public string? IconState;

    /// <summary>
    /// Optional wall disguise for a closed or welded secret door.
    /// </summary>
    [DataField]
    public EnvironmentThemeSecretDoorProfile? SecretDoor;
}
