using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared.Paper;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class PaperComponent : Component
{
    [DataField("content"), AutoNetworkedField]
    public string Content { get; set; } = "";

    // Arcane-Start
    /// <summary>
    ///     Version of the saved text, advanced only when its content changes.
    /// </summary>
    [AutoNetworkedField] public uint ContentRevision;

    internal readonly HashSet<EntityUid> Editors = new();
    internal readonly Dictionary<EntityUid, PaperSaveResultMessage> LastSaves = new();
    // Arcane-End

    [DataField("contentSize")]
    public int ContentSize { get; set; } = 10000;

    [DataField("stampedBy"), AutoNetworkedField]
    public List<StampDisplayInfo> StampedBy { get; set; } = new();

    /// <summary>
    ///     Stamp to be displayed on the paper, state from bureaucracy.rsi
    /// </summary>
    [DataField("stampState"), AutoNetworkedField]
    public string? StampState { get; set; }

    [DataField, AutoNetworkedField]
    public bool EditingDisabled;

    /// <summary>
    /// Sound played after writing to the paper.
    /// </summary>
    [DataField("sound")]
    public SoundSpecifier? Sound { get; private set; } = new SoundCollectionSpecifier("PaperScribbles", AudioParams.Default.WithVariation(0.1f));

    [Serializable, NetSerializable]
    public sealed class PaperBoundUserInterfaceState : BoundUserInterfaceState
    {
        public readonly string Text;
        public readonly List<StampDisplayInfo> StampedBy;
        public readonly PaperAction Mode;
        public readonly uint ContentRevision; // Arcane

        public PaperBoundUserInterfaceState(string text, List<StampDisplayInfo> stampedBy, PaperAction mode = PaperAction.Read, uint contentRevision = 0) // Arcane-Edit: include saved text version
        {
            Text = text;
            StampedBy = stampedBy;
            Mode = mode;
            ContentRevision = contentRevision; // Arcane
        }
    }

    [Serializable, NetSerializable]
    public sealed class PaperInputTextMessage : BoundUserInterfaceMessage
    {
        public readonly string Text;
        public readonly Guid SaveId; // Arcane
        public readonly uint ExpectedRevision; // Arcane

        public PaperInputTextMessage(string text, Guid saveId = default, uint expectedRevision = 0) // Arcane-Edit: Correlate saves and validate the draft version
        {
            Text = text;
            SaveId = saveId; // Arcane
            ExpectedRevision = expectedRevision; // Arcane
        }
    }

    // Arcane-Start
    [Serializable, NetSerializable]
    public sealed class PaperSaveResultMessage(Guid saveId, bool accepted, uint revision, bool conflict) : BoundUserInterfaceMessage
    {
        public readonly Guid SaveId = saveId;
        public readonly bool Accepted = accepted;
        public readonly uint Revision = revision;
        public readonly bool Conflict = conflict;
    }
    [Serializable, NetSerializable]
    public sealed class PaperEditModeQueryMessage : BoundUserInterfaceMessage;

    [Serializable, NetSerializable]
    public sealed class PaperEditModeMessage(bool editing) : BoundUserInterfaceMessage
    {
        public readonly bool Editing = editing;
    }
    // Arcane-End

    [Serializable, NetSerializable]
    public enum PaperUiKey
    {
        Key
    }

    [Serializable, NetSerializable]
    public enum PaperAction
    {
        Read,
        Write,
    }

    [Serializable, NetSerializable]
    public enum PaperVisuals : byte
    {
        Status,
        Stamp
    }

    [Serializable, NetSerializable]
    public enum PaperStatus : byte
    {
        Blank,
        Written
    }
}
