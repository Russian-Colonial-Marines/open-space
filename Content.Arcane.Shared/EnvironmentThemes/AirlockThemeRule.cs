namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Themed body and effects for an airlock's current native (including painted) atlas.
/// </summary>
[DataDefinition]
public sealed partial class AirlockThemeRule
{
    /// <summary>
    /// Optional prototype roots that distinguish historical skins sharing one native atlas.
    /// An empty set is the fallback for that atlas; the closest prototype ancestor takes precedence.
    /// </summary>
    [DataField]
    public HashSet<EntProtoId> Prototypes = [];

    /// <summary>
    /// Native body atlas relative to Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath SourceBodyRsi;

    /// <summary>
    /// Replacement body atlas relative to Textures.
    /// </summary>
    [DataField(required: true)]
    public ResPath TargetBodyRsi;

    /// <summary>
    /// Replacement atlas for keyed effect layers.
    /// </summary>
    [DataField(required: true)]
    public ResPath TargetEffectsRsi;

    /// <summary>
    /// Preserves the native welded overlay; false uses the themed effect atlas.
    /// </summary>
    [DataField]
    public bool KeepNativeWelded = true;

    /// <summary>
    /// Optional facade alignment for themed layers. Wide doors keep rotating with their opening.
    /// </summary>
    [DataField]
    public bool? SnapCardinals;

    /// <summary>
    /// Optional exposed maintenance-panel state while the door is closed.
    /// </summary>
    [DataField]
    public string? ClosedPanelSpriteState;
}
