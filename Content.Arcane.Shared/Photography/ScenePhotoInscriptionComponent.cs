using Robust.Shared.GameStates;

namespace Content.Arcane.Shared.Photography;

/// <summary>
/// Permanent inscription on a printed photograph. A title and a stamp are mutually exclusive.
/// </summary>
[RegisterComponent]
public sealed partial class ScenePhotoInscriptionComponent : Component
{
    public const int MaxCaptionLength = 80;

    /// <summary>
    /// Player-entered title written in ink.
    /// </summary>
    [DataField]
    public string? Caption;

    /// <summary>
    /// Localization key or text configured on the stamp at the moment it was applied.
    /// </summary>
    [DataField]
    public string? StampName;

    public bool IsFinalized => Caption != null || StampName != null;

    // Active editors and their original pens never persist through a map save.
    public readonly Dictionary<EntityUid, EntityUid> Editors = new();
}

/// <summary>
/// Prevents a hand labeler from renaming a signed or stamped photograph.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class FinalizedScenePhotoComponent : Component;
