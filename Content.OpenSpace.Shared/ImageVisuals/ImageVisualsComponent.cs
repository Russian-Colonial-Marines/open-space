namespace Content.OpenSpace.Shared.ImageVisuals;

/// <summary>
/// Server-configured image for an entity's read-only viewer.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ImageVisualsComponent : Component
{
    /// <summary>
    /// Absolute VFS path to a static WebP under /Textures or /Uploaded.
    /// </summary>
    [DataField(required: true), AutoNetworkedField, ViewVariables(VVAccess.ReadWrite)]
    public ResPath ImagePath = ResPath.Empty;

    /// <summary>
    /// Preferred window dimensions in UI units, independent of the image resolution.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Vector2i InitialSize = new(600, 800);

    /// <summary>
    /// Optional Fluent key overriding the entity name in the caption.
    /// </summary>
    [DataField, AutoNetworkedField]
    public LocId? Title;

    /// <summary>
    /// Optional Fluent key for the image caption.
    /// </summary>
    [DataField, AutoNetworkedField]
    public LocId? Description;
}

[Serializable, NetSerializable]
public enum ImageVisualsUiKey : byte
{
    Key,
}
