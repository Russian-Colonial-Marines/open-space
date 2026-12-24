using Content.Arcane.Common.Preferences;
using Content.Shared.AlertLevel;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Roles;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared.Chat;

/// <summary>
/// Identifies the presentation of a server announcement without changing its chat routing.
/// </summary>
[Serializable, NetSerializable]
public enum AnnouncementKind : byte
{
    Station,
    CentralCommand,
    Event,
    Priority,
    Syndicate,
    Silicon,
    Custom,
    Server,
    StationAlert,
    Evacuation,
}

/// <summary>
/// Optional card metadata; the unformatted body and legacy chat text remain on the chat message.
/// </summary>
[Serializable, NetSerializable]
public sealed record ChatAnnouncement(
    AnnouncementKind Kind,
    string? Sender = null,
    LocId? SenderLocId = null,
    ArrivalPortraitSnapshot? ArrivalPortrait = null,
    string? BadgeOverride = null,
    SpriteSpecifier? Thumbnail = null,
    Color? AccentOverride = null,
    ProtoId<AnnouncementPresetPrototype>? Preset = null,
    AnnouncementIconMode IconMode = AnnouncementIconMode.Default,
    bool? FrameIcon = null,
    SpriteSpecifier? SmallThumbnail = null,
    StationAlertHeading? AlertHeading = null)
{
    public const int MaxHeadingLength = 160;
}

/// <summary>
/// Selects how an announcement displays a stock icon or explicitly chosen media.
/// </summary>
[Serializable, NetSerializable]
public enum AnnouncementIconMode : byte
{
    Default,
    None,
    Small,
    Large,
    /// <summary>
    /// Uses SmallThumbnail and Thumbnail as separate slots, without a stock fallback.
    /// </summary>
    Independent,
}

/// <summary>
/// Public visual data only. It can render without the character being in the recipient's PVS.
/// </summary>
[Serializable, NetSerializable]
public sealed record ArrivalPortraitSnapshot(
    ProtoId<SpeciesPrototype> Species,
    Sex Sex,
    HumanoidCharacterAppearance Appearance,
    ProtoId<JobPrototype> Job,
    ArrivalHairGradient? HairGradient = null,
    ProtoId<JobAlternateTitlePrototype>? AlternateTitle = null,
    Gender? Gender = null,
    Color? WingTipColor = null);

/// <summary>
/// A station name and alert prototype for resolving the heading in the receiving client's culture.
/// </summary>
[Serializable, NetSerializable]
public sealed record StationAlertHeading(string StationName, ProtoId<AlertLevelPrototype> Level);

/// <summary>
/// Public hair gradient styling copied from character customization for arrival portraits.
/// </summary>
[Serializable, NetSerializable]
public sealed record ArrivalHairGradient(
    Color RootColor,
    Color TipColor,
    HairGradientStyle Style,
    float Offset);
