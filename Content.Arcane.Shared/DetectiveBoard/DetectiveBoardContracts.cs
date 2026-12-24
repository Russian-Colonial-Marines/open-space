using Content.Arcane.Shared.Forensics;
using Content.Arcane.Shared.Paint;
using Content.Arcane.Shared.Photography;
using Content.Shared.Paper;

namespace Content.Arcane.Shared.DetectiveBoard;

[RegisterComponent]
public sealed partial class DetectiveBoardComponent : Component
{
    public const string CasesContainer = "cases";

    /// <summary>
    /// Lifetime count for the board creation limit; removing a folder does not refund it.
    /// </summary>
    [DataField]
    public int CreatedCases;
}

/// <summary>
/// A portable case stores layout only; physical evidence remains in its container.
/// </summary>
[RegisterComponent]
public sealed partial class DetectiveCaseComponent : Component
{
    public const string EvidenceContainer = "evidence";

    /// <summary>
    /// Player-supplied case name. An empty value keeps the prototype name on the folder.
    /// </summary>
    [DataField]
    public string Title = "";

    /// <summary>
    /// Permanently lock case contents and layout, even after the folder returns to a board.
    /// </summary>
    [DataField]
    public bool Sealed;

    /// <summary>
    /// Last issued card ID. Removed IDs are not reused by later links or commands.
    /// </summary>
    [DataField]
    public int NextCard;

    /// <summary>
    /// Layout keyed by stable card ID. Physical originals belong in the evidence container.
    /// </summary>
    [DataField]
    public Dictionary<int, DetectiveCard> Cards = new();

    /// <summary>
    /// Connections between cards in this folder only, with their chosen pin sides.
    /// </summary>
    [DataField]
    public List<DetectiveLink> Links = new();
}

[DataDefinition]
public sealed partial class DetectiveCard
{
    /// <summary>
    /// Top-left corner in canvas coordinates before the viewer applies pan and zoom.
    /// </summary>
    [DataField]
    public Vector2i Position;

    /// <summary>
    /// Card dimensions in canvas units, constrained by DetectiveBoardRules.
    /// </summary>
    [DataField]
    public Vector2i Size = DetectiveBoardRules.CardSize;

    /// <summary>
    /// Optional display label; leaving it empty uses the original item or note label.
    /// </summary>
    [DataField]
    public string CustomTitle = "";

    /// <summary>
    /// Reference to the physical original in the folder, not a snapshot of its contents.
    /// </summary>
    [DataField]
    public EntityUid? Item;

    /// <summary>
    /// Treat a sheet created by the board as a note rather than an attached document.
    /// </summary>
    [DataField]
    public bool IsNote;
}

[DataDefinition, Serializable, NetSerializable]
public sealed partial record DetectiveLink
{
    /// <summary>
    /// Lower of the two linked card IDs, independent of drag direction.
    /// </summary>
    [DataField]
    public int First;

    /// <summary>
    /// Higher card ID in the canonical pair. Each pair can be linked only once.
    /// </summary>
    [DataField]
    public int Second;

    /// <summary>
    /// Attach to the right pin of the lower ID card instead of its left pin.
    /// </summary>
    [DataField]
    public bool FirstRight;

    /// <summary>
    /// Attach to the right pin of the higher ID card instead of its left pin.
    /// </summary>
    [DataField]
    public bool SecondRight;

    public DetectiveLink() {}

    public DetectiveLink(int first, int second, bool firstRight = false, bool secondRight = false)
    {
        if (first > second)
            (first, second, firstRight, secondRight) = (second, first, secondRight, firstRight);

        First = first;
        Second = second;
        FirstRight = firstRight;
        SecondRight = secondRight;
    }
}

public static class DetectiveBoardRules
{
    public static readonly Vector2i CanvasSize = new(1200, 720);
    public static readonly Vector2i CardSize = new(150, 100);
    public static readonly Vector2i MinCardSize = new(105, 70);
    public static readonly Vector2i MaxCardSize = new(450, 300);
    public const int CaseLimit = 8;
    public const int BoardCaseCreationLimit = 8;
    public const int RoundCaseCreationLimit = 32;
    public const int CardLimit = 12;
    public const int LinkLimit = 24;
    public const int PaperLimit = 12;
    public const int PaperTextLimit = 12000;
    public const int DrawingSizeLimit = 128;
    public const int TitleLimit = 48;
    public const int NoteLimit = 700;
    public const int DetailPageLimit = 2500;
    public const int TapeTranscriptLimit = 64000;
    public const int TapeCueLabelLimit = 256;

    public static Vector2i ClampSize(Vector2i size)
        => new(Math.Clamp(size.X, MinCardSize.X, MaxCardSize.X),
            Math.Clamp(size.Y, MinCardSize.Y, MaxCardSize.Y));

    public static Vector2i Clamp(Vector2i point) => Clamp(point, CardSize);

    public static Vector2i Clamp(Vector2i point, Vector2i size)
    {
        size = ClampSize(size);
        return new Vector2i(Math.Clamp(point.X, 0, CanvasSize.X - size.X),
            Math.Clamp(point.Y, 0, CanvasSize.Y - size.Y));
    }
}

[Serializable, NetSerializable]
public enum DetectiveBoardKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public enum DetectiveCommand : byte
{
    Sync,
    NewCase,
    SelectCase,
    Rename,
    TakeCase,
    DeleteCase,
    Note,
    AttachHeld,
    TakeBlank,
    Move,
    Link,
    Unlink,
    Inspect,
    Remove,
    Resize,
    RenameCard,
}

[Serializable, NetSerializable]
public enum DetectiveEvidenceKind : byte
{
    Note,
    Paper,
    Forensics,
    Tape,
    Photo,
    Fingerprint,
    Drawing,
    FieldSample,
}

[Serializable, NetSerializable]
public sealed class DetectiveBoardCommandMessage(
    DetectiveCommand command,
    NetEntity folder = default,
    int card = 0,
    int other = 0,
    Vector2i position = default,
    string text = "",
    Vector2i size = default,
    bool firstRight = false,
    bool secondRight = false) : BoundUserInterfaceMessage
{
    public readonly DetectiveCommand Command = command;
    public readonly NetEntity Folder = folder;
    public readonly int Card = card;
    public readonly int Other = other;
    public readonly Vector2i Position = position;
    public readonly string Text = text;
    public readonly Vector2i Size = size;
    public readonly bool FirstRight = firstRight;
    public readonly bool SecondRight = secondRight;
}

[Serializable, NetSerializable]
public sealed record DetectiveCaseEntry(NetEntity Folder, string Name);

[Serializable, NetSerializable]
public sealed record DetectiveCardEntry(int Id, Vector2i Position, DetectiveEvidenceKind Kind, string Title, Vector2i Size, string CustomTitle);

[Serializable, NetSerializable]
public sealed class DetectiveBoardSnapshot(
    bool isBoard,
    DetectiveCaseEntry[] cases,
    NetEntity selected,
    DetectiveCardEntry[] cards,
    DetectiveLink[] links,
    int blankPaper,
    bool isSealed,
    int freeCasesRemaining = DetectiveBoardRules.BoardCaseCreationLimit) : BoundUserInterfaceMessage
{
    public readonly bool IsBoard = isBoard;
    public readonly DetectiveCaseEntry[] Cases = cases;
    public readonly NetEntity Selected = selected;
    public readonly DetectiveCardEntry[] Cards = cards;
    public readonly DetectiveLink[] Links = links;
    public readonly int BlankPaper = blankPaper;
    public readonly bool IsSealed = isSealed;
    public readonly int FreeCasesRemaining = freeCasesRemaining;

    public bool CanEdit => IsBoard && !IsSealed;
}

[Serializable, NetSerializable]
public readonly record struct DetectiveTapeCue(int Offset, LocId Text);

[Serializable, NetSerializable]
public sealed class DetectiveEvidenceDetail(
    NetEntity folder,
    int card,
    string title,
    string text,
    byte[]? pixels,
    int page,
    int pages,
    PaperComponent.PaperBoundUserInterfaceState? paper = null,
    string? paperPrototype = null,
    PaintImage? drawing = null,
    bool truncated = false,
    ForensicSampleIdentity? fieldSample = null,
    DetectiveTapeCue[]? tapeCues = null,
    ScenePhotoInscriptionState? photoInscription = null) : BoundUserInterfaceMessage
{
    public readonly NetEntity Folder = folder;
    public readonly int Card = card;
    public readonly string Title = title;
    public readonly string Text = text;
    public readonly byte[]? Pixels = pixels;
    public readonly int Page = page;
    public readonly int Pages = pages;
    public readonly PaperComponent.PaperBoundUserInterfaceState? Paper = paper;
    public readonly string? PaperPrototype = paperPrototype;
    public readonly PaintImage? Drawing = drawing;
    public readonly bool Truncated = truncated;
    public readonly ForensicSampleIdentity? FieldSample = fieldSample;
    public readonly DetectiveTapeCue[]? TapeCues = tapeCues;
    public readonly ScenePhotoInscriptionState? PhotoInscription = photoInscription;
}

[Serializable, NetSerializable]
public sealed class DetectivePhotoPreview(NetEntity folder, int card, byte[] pixels) : BoundUserInterfaceMessage
{
    public const int Side = 24;
    public const int Size = Side * Side * 3;
    public readonly NetEntity Folder = folder;
    public readonly int Card = card;
    public readonly byte[] Pixels = pixels;
}
