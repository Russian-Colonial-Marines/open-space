using Robust.Shared.Map;

namespace Content.Arcane.Shared.Photography;

/// <summary>
/// Printed image bytes; kept on the item, not sent as component state.
/// </summary>
[RegisterComponent]
public sealed partial class ScenePhotoComponent : Component
{
    /// <summary>
    /// Server-side RGB bytes of the printed scene; null until a valid capture arrives.
    /// </summary>
    [DataField]
    public byte[]? Pixels;

    /// <summary>
    /// Stable identifier shared by all audit entries for this exposure, if archived.
    /// </summary>
    [DataField]
    public Guid? AuditId;

    /// <summary>
    /// Round containing the archived image referenced by AuditId.
    /// </summary>
    [DataField]
    public int AuditRound;

    public EntityUid? LastHolder;
    public EntityUid? LastLoggedPickup;
    public EntityUid? LastLoggedDrop;
    public TimeSpan NextPickupLog;
    public TimeSpan NextDropLog;
}

public static class ScenePhotoRules
{
    public const int Side = 96;
    public const int PixelBytes = Side * Side * 3;
    public const float WorldSide = 3f;
    public const float SubjectRange = 6f;
    public const int LiveLimit = 128;
    public const int PendingLimit = 8;
    public const int RoundLimit = 256;

    public static bool ValidImage(byte[]? pixels) => pixels?.Length == PixelBytes;
}

[Serializable, NetSerializable]
public sealed class SceneCaptureRequest(uint ticket, NetCoordinates center) : EntityEventArgs
{
    public readonly uint Ticket = ticket;
    public readonly NetCoordinates Center = center;
}

[Serializable, NetSerializable]
public enum ScenePhotoUiKey : byte
{
    Key,
    EditCaption,
}

[Serializable, NetSerializable]
public sealed class ScenePhotoImageMessage(byte[]? pixels) : BoundUserInterfaceMessage
{
    /// <summary>
    /// Scene pixels, or null when the paper print has no scene image.
    /// </summary>
    public readonly byte[]? Pixels = pixels;
}

[Serializable, NetSerializable]
public sealed class ScenePhotoLoadMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class ScenePhotoSaveCaptionMessage(string caption) : BoundUserInterfaceMessage
{
    public readonly string Caption = caption;
}

[Serializable, NetSerializable]
public sealed class ScenePhotoInscriptionState(string? caption, string? stampName) : BoundUserInterfaceState
{
    public readonly string? Caption = caption;
    public readonly string? StampName = stampName;
}
