// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Speech;
using Content.Trauma.Common.Language;

namespace Content.Goobstation.Shared.TapeRecorder;

/// <summary>
/// Every chat event recorded on a tape is saved in this format
/// </summary>
[DataDefinition]
public sealed partial class TapeCassetteRecordedMessage : IComparable<TapeCassetteRecordedMessage>
{
    /// <summary>
    /// Number of seconds since the start of the tape that this event was recorded at
    /// </summary>
    [DataField(required: true)]
    public float Timestamp = 0;

    /// <summary>
    /// The name of the entity that spoke
    /// </summary>
    [DataField]
    public string? Name;

    /// <summary>
    /// The verb used for this message.
    /// </summary>
    [DataField]
    public ProtoId<SpeechVerbPrototype>? Verb;

    /// <summary>
    /// What was spoken
    /// </summary>
    [DataField]
    public string Message = string.Empty;

    /// <summary>
    /// The language used, falls back to tau-ceti common.
    /// </summary>
    [DataField]
    public ProtoId<LanguagePrototype>? Language;

    // Arcane-Start
    /// <summary>
    /// A transcript-only cue, not speech to be re-broadcast by tape playback.
    /// </summary>
    [DataField]
    public bool AudibleCue;

    /// <summary>
    /// Trusted localization key for an intact recorded cue; absent on legacy, speech, or damaged entries.
    /// </summary>
    [DataField]
    public LocId? CueText;
    // Arcane-End

    public TapeCassetteRecordedMessage(float timestamp, string name, ProtoId<SpeechVerbPrototype> verb, string message, ProtoId<LanguagePrototype>? language)
    {
        Timestamp = timestamp;
        Name = name;
        Verb = verb;
        Message = message;
        Language = language;
    }

    public int CompareTo(TapeCassetteRecordedMessage? other)
    {
        if (other == null)
            return 0;

        return (int) (Timestamp - other.Timestamp);
    }
}
