// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Chat.Systems;
using Content.Server.Hands.Systems;
using Content.Shared.Chat;
using Content.Shared.Paper;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Content.Goobstation.Shared.TapeRecorder;
using System.Text;
using System.Linq; // Arcane

namespace Content.Goobstation.Server.TapeRecorder;

public sealed partial class TapeRecorderSystem : SharedTapeRecorderSystem
{
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private PaperSystem _paper = default!;

    private StringBuilder _text = new();

    public override void Initialize()
    {
        base.Initialize();

        Subs.BuiEvents<TapeRecorderComponent>(TapeRecorderUIKey.Key, subs =>
        {
            subs.Event<PrintTapeRecorderMessage>(OnPrintMessage);
        });
    }

    /// <summary>
    /// Given a time range, play all messages on a tape within said range, [start, end)].
    /// Split into this system as shared does not have ChatSystem access
    /// </summary>
    protected override void ReplayMessagesInSegment(Entity<TapeRecorderComponent> ent, TapeCassetteComponent tape, float segmentStart, float segmentEnd)
    {
        var voice = EnsureComp<VoiceOverrideComponent>(ent);
        var speech = EnsureComp<SpeechComponent>(ent);

        foreach (var message in tape.RecordedData)
        {
            // Arcane-Start
            if (message.AudibleCue)
                continue;
            // Arcane-End
            if (message.Timestamp < tape.CurrentPosition || message.Timestamp >= segmentEnd)
                continue;

            //Change the voice to match the speaker
            voice.NameOverride = message.Name ?? ent.Comp.DefaultName;
            // TODO: mimic the exact string chosen when the message was recorded
            var verb = message.Verb ?? SharedChatSystem.DefaultSpeechVerb;
            speech.SpeechVerb = ProtoMan.Index<SpeechVerbPrototype>(verb);
            //Play the message
            _chat.TrySendInGameICMessage(ent, message.Message, InGameICChatType.Speak, false,
                languageOverride: ProtoMan.Index(message.Language ?? tape.DefaultLanguage));
        }
    }

    // Arcane-Start
    /// <summary>
    /// Whether this recorder is currently in recording mode with a cassette present.
    /// Call before performing endpoint audibility checks.
    /// </summary>
    public bool IsRecording(Entity<TapeRecorderComponent> recorder)
        => recorder.Comp.Mode == TapeRecorderMode.Recording &&
           HasComp<ActiveTapeRecorderComponent>(recorder) &&
           TryGetTapeCassette(recorder, out _);
    // Arcane-End

    // Arcane-Edit-Start: Record admitted speech through the Arcane caller instead of OnListen.
    /// <summary>
    /// Record speech already admitted by the caller's audibility policy. Derives the spoken
    /// name, voice verb and language from the source; stops the recorder if the cassette is full.
    /// </summary>
    public void RecordSpeech(Entity<TapeRecorderComponent> ent, ListenEvent args)
    {
        if (args.Source == ent.Owner || !TryReserveEntry(ent, out var tape))
            return;
        // Arcane-Edit-End

        var nameEv = new TransformSpeakerNameEvent(args.Source, Name(args.Source));
        RaiseLocalEvent(args.Source, nameEv);

        var verb = _chat.GetSpeechVerb(args.Source, args.Message);
        // Arcane-Edit-Start: Append to the reserved cassette using the current position.
        tape.Buffer.Add(new TapeCassetteRecordedMessage(tape.CurrentPosition, nameEv.VoiceName, verb, args.Message, args.Language));
        // Arcane-Edit-End
        // Arcane-Start
        var recorded = new TapeRecordedEvent(ent);
        RaiseLocalEvent(args.Source, ref recorded);
        // Arcane-End
    }

    // Arcane-Start
    /// <summary>
    /// Record a typed transcript cue at the current cassette position.
    /// Cues are printed but are not spoken on playback.
    /// </summary>
    public void RecordCue(Entity<TapeRecorderComponent> ent, LocId transcript)
    {
        if (!TryReserveEntry(ent, out var tape))
            return;

        tape.Buffer.Add(new TapeCassetteRecordedMessage(tape.CurrentPosition, string.Empty,
            SharedChatSystem.DefaultSpeechVerb, string.Empty, tape.DefaultLanguage)
        {
            AudibleCue = true,
            CueText = transcript,
        });
    }

    private bool TryReserveEntry(Entity<TapeRecorderComponent> ent,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TapeCassetteComponent? tape)
    {
        tape = null;
        if (ent.Comp.Mode != TapeRecorderMode.Recording || !HasComp<ActiveTapeRecorderComponent>(ent)
            || !TryGetTapeCassette(ent, out var cassette))
            return false;

        var remaining = cassette.Comp.RecordedData.Count + cassette.Comp.Buffer.Count;
        if (remaining >= MaxTapeEntries)
        {
            var end = RecordingSegmentEnd(cassette.Comp, (float) Timing.TickPeriod.TotalSeconds);
            foreach (var entry in cassette.Comp.RecordedData)
            {
                if (InRecordingSegment(entry, cassette.Comp.CurrentPosition, end))
                    remaining--;
            }
        }

        if (remaining >= MaxTapeEntries || cassette.Comp.CurrentPosition >= cassette.Comp.MaxCapacity.TotalSeconds)
        {
            SetMode(ent, TapeRecorderMode.Stopped);
            var full = new TapeRecordingFullEvent();
            RaiseLocalEvent(ent, ref full);
            return false;
        }

        tape = cassette.Comp;
        return true;
    }
    // Arcane-End

    private void OnPrintMessage(Entity<TapeRecorderComponent> ent, ref PrintTapeRecorderMessage args)
    {
        var (uid, comp) = ent;

        if (comp.CooldownEndTime > Timing.CurTime)
            return;

        if (!TryGetTapeCassette(ent, out var cassette))
            return;

        comp.CooldownEndTime = Timing.CurTime + comp.PrintCooldown;

        var paper = Spawn(comp.PaperPrototype, Transform(ent).Coordinates);

        // Arcane-Edit-Start: Preserve the cassette's data when reading a transcript.
        var data = cassette.Comp.RecordedData.OrderBy(entry => entry.Timestamp);
        // Arcane-Edit-End

        // Looking if player's entity exists to give paper in its hand
        var player = args.Actor;
        if (Exists(player))
            _hands.PickupOrDrop(player, paper, checkActionBlocker: false);

        if (!TryComp<PaperComponent>(paper, out var paperComp))
            return;

        Audio.PlayPvs(comp.PrintSound, ent);

        _text.Clear();
        _text.AppendLine(Loc.GetString("tape-recorder-print-start-text"));
        _text.AppendLine();
        foreach (var message in data) // Arcane-Edit: cassette.Comp.RecordedData > data
        {
            var name = message.CueText.HasValue ? Loc.GetString("arcane-tape-sound-source") : message.Name ?? ent.Comp.DefaultName; // Arcane-Edit: message.Name ?? ent.Comp.DefaultName > message.CueText.HasValue ? Loc.GetString("arcane-tape-sound-source") : message.Name ?? ent.Comp.DefaultName
            var body = message.CueText is { } cue ? Loc.GetString(cue) : message.Message; // Arcane
            var time = TimeSpan.FromSeconds((double) message.Timestamp);

            _text.AppendLine(Loc.GetString("tape-recorder-print-message-text",
                ("time", time.ToString(@"hh\:mm\:ss")),
                ("source", name),
                ("message", body))); // Arcane-Edit: message.Message > body
        }
        _text.AppendLine();
        _text.Append(Loc.GetString("tape-recorder-print-end-text"));

        _paper.SetContent((paper, paperComp), _text.ToString());
    }
}

// Arcane-Start
/// <summary>
/// Raised on the speaker once their speech has been accepted into the recorder buffer.
/// </summary>
[ByRefEvent]
public readonly record struct TapeRecordedEvent(EntityUid Recorder);

/// <summary>
/// Raised on the recorder when it stops because a new entry cannot fit.
/// </summary>
[ByRefEvent]
public readonly record struct TapeRecordingFullEvent;
// Arcane-End
