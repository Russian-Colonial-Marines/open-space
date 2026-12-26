#nullable enable
using System.IO;
using System.IO.Compression;
using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.IntegrationTests.Tests._Arcane;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Server.Radio;
using Content.OpenSpace.Shared.Radio;
using Content.Server.Chat.Systems;
using Content.Shared.Chat;
using Content.Shared.Speech;
using Content.Trauma.Common.Language;
using Content.Trauma.Common.Language.Components;
using Content.Trauma.Shared.Language.Systems;
using Robust.Shared;
using Robust.Shared.ContentPack;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Replays;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class HandheldRadioReplayTest : InteractionTest
{
    private const HandheldRadioUiKey Key = HandheldRadioUiKey.Key;

    protected override string PlayerPrototype => "MobHuman";

    [TestPrototypes]
    private const string Prototypes = """
- type: entity
  id: OpenSpaceTestHandheldRadioSpeaker
  parent: RadioHandheldSecurity
  components:
  - type: RadioSpeaker
    speakNormally: true
""";

    [Test]
    public async Task PrivateSubfrequenciesAreOmittedFromSharedRadioReplay()
    {
        const string commonDefault = "Replay common default transmission.";
        const string securityDefault = "Replay security default transmission.";
        const string syndicateDefault = "Replay syndicate default transmission.";
        const string commonAlternative = "Replay public alternative transmission.";
        const string securityPrivate = "Replay private security transmission.";
        const string syndicatePrivate = "Replay private syndicate transmission.";
        const string playerWhisper = "Replay ordinary player whisper.";
        const string recordingName = "handheld-radio-privacy";

        var ordinary = await OpenPoweredRadio("RadioHandheld");
        var ordinaryListener = await OpenPoweredRadio("RadioHandheld");
        var security = await OpenPoweredRadio("RadioHandheldSecurity");
        var securityListener = await OpenPoweredRadio("RadioHandheldSecurity");
        var securityLoudspeaker = await OpenPoweredRadio("OpenSpaceTestHandheldRadioSpeaker");
        var syndicate = await OpenPoweredRadio("RadioHandheldSyndicate");

        var recorder = Server.ResolveDependency<IReplayRecordingManager>();
        var serializer = Server.ResolveDependency<IRobustSerializer>();
        var directory = new VirtualWritableDirProvider();
        var wasEnabled = Server.CfgMan.GetCVar(CVars.ReplayServerRecordingEnabled);
        var path = new ResPath(Server.CfgMan.GetCVar(CVars.ReplayDirectory)).ToRootedPath()
            / new ResPath(recordingName + ".zip");

        try
        {
            await Server.WaitAssertion(() =>
            {
                Server.CfgMan.SetCVar(CVars.ReplayServerRecordingEnabled, true);
                Assert.That(recorder.TryStartRecording(directory, recordingName), Is.True);
                Speak(ordinary, commonDefault);
                Speak(security, securityDefault);
                Speak(syndicate, syndicateDefault);
            });
            await RunTicks(10);

            await TuneNext(ordinary);
            await TuneNext(ordinaryListener);
            await TuneNext(security);
            await TuneNext(securityListener);
            await TuneNext(securityLoudspeaker);
            await TuneNext(syndicate);
            await Server.WaitAssertion(() =>
            {
                var listener = SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(securityListener));
                listener.ExpectedSource = ToServer(security);
                Speak(ordinary, commonAlternative);
                Speak(security, securityPrivate);
                Assert.That(listener.Messages, Has.Count.EqualTo(1), "Replay privacy must not block live delivery.");
                Speak(syndicate, syndicatePrivate);
                SEntMan.System<ChatSystem>().TrySendInGameICMessage(SPlayer, playerWhisper,
                    InGameICChatType.Whisper, ChatTransmitRange.Normal, checkRadioPrefix: false);
            });
            await RunTicks(10);

            await Pair.RunUntilSynced();
            await Client.WaitAssertion(() =>
            {
                var history = UiMan.GetUIController<ChatUIController>().History.Select(item => item.Msg);
                Assert.That(history.Any(chat => chat.Channel == ChatChannel.Whisper &&
                    chat.SenderEntity == securityListener && chat.Message == securityPrivate), Is.True,
                    "A nearby player must still hear a private transmission relayed by the receiver.");
                Assert.That(history.Any(chat => chat.Channel == ChatChannel.Local &&
                    chat.SenderEntity == securityLoudspeaker && chat.Message == securityPrivate), Is.True,
                    "A compatible loudspeaker must still audibly relay the private transmission.");
            });

            await Server.WaitPost(() => recorder.StopRecording());
            await recorder.WaitWriteTasks();
            await Server.WaitAssertion(() =>
            {
                var messages = ReadChatMessages(directory, path, serializer);
                var radioMessages = messages.Where(chat => chat.Channel == ChatChannel.Radio)
                    .Select(chat => chat.Message);
                Assert.That(radioMessages, Does.Contain(commonDefault));
                Assert.That(radioMessages, Does.Contain(securityDefault));
                Assert.That(radioMessages, Does.Contain(syndicateDefault));
                Assert.That(radioMessages, Does.Contain(commonAlternative));
                Assert.That(radioMessages, Does.Not.Contain(securityPrivate));
                Assert.That(radioMessages, Does.Not.Contain(syndicatePrivate));

                AssertReplaySpeech(commonDefault, ordinaryListener, ChatChannel.Whisper);
                AssertReplaySpeech(commonAlternative, ordinaryListener, ChatChannel.Whisper);
                AssertReplaySpeech(securityDefault, securityListener, ChatChannel.Whisper);
                AssertReplaySpeech(securityDefault, securityLoudspeaker, ChatChannel.Local);
                AssertReplaySpeech(playerWhisper, Player, ChatChannel.Whisper);

                Assert.That(messages.Any(chat => chat.Message == securityPrivate), Is.False,
                    "Private text must not be re-recorded as the receiver's local chat.");

                void AssertReplaySpeech(string text, NetEntity sender, ChatChannel channel)
                {
                    Assert.That(messages.Any(chat => chat.Message == text &&
                        chat.SenderEntity == sender && chat.Channel == channel), Is.True,
                        $"Expected replay {channel} from {sender}: {text}");
                }
            });
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                if (recorder.IsRecording)
                    recorder.StopRecording();
                Server.CfgMan.SetCVar(CVars.ReplayServerRecordingEnabled, wasEnabled);
            });
            await recorder.WaitWriteTasks();
        }
    }

    [Test]
    public async Task RepeatedSpeechIsDeliveredAfterLanguageObfuscation()
    {
        const string phrase = "Repeated transmission from a speaker who cannot understand this language.";
        var sender = await OpenPoweredRadio("RadioHandheld");
        var receiver = await OpenPoweredRadio("RadioHandheld");
        var speaker = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            speaker = SSpawnAtPosition(null, SEntMan.GetCoordinates(PlayerCoords));
            SEntMan.AddComponent<LanguageSpeakerComponent>(speaker);
            var language = SEntMan.System<SharedLanguageSystem>();
            ProtoId<LanguagePrototype> basicId = "TauCetiBasic";
            var basic = ProtoMan.Index(basicId);
            language.AddLanguage(speaker, basic.ID, addSpoken: true, addUnderstood: false);
            Assert.That(language.CanSpeak(speaker, basic.ID), Is.True);
            Assert.That(language.CanUnderstand(speaker, basic.ID), Is.False);
            var expected = language.ObfuscateSpeech(phrase, basic, speaker);
            Assert.That(expected, Is.Not.EqualTo(phrase), "The test must exercise a changed message.");

            var probe = SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(receiver));
            probe.ExpectedSource = ToServer(sender);
            SEntMan.EventBus.RaiseLocalEvent(ToServer(sender), new ListenEvent(phrase, speaker, basic.ID));
            Assert.That(probe.Messages, Is.EqualTo(new[] { expected }));
        });

        await RunTicks(10);
        await Server.WaitAssertion(() =>
        {
            // The mic's per-tick deduplication has expired. The transport must not retain
            // the earlier raw message after it obfuscated and delivered that message.
            SEntMan.EventBus.RaiseLocalEvent(ToServer(sender), new ListenEvent(phrase, speaker, "TauCetiBasic"));
            var probe = SEntMan.GetComponent<P09RadioProbeComponent>(ToServer(receiver));
            Assert.That(probe.Messages, Has.Count.EqualTo(2));
            Assert.That(probe.Messages[1], Is.EqualTo(probe.Messages[0]));
        });
    }

    private async Task<NetEntity> OpenPoweredRadio(string prototype)
    {
        var radio = await Spawn(prototype, PlayerCoords);
        await Activate(radio);
        await Pair.RunUntilSynced();
        await SendBui(Key, new HandheldRadioSetPowerMessage(true), radio);
        await RunTicks(30);
        await Server.WaitAssertion(() => Assert.That(State(radio).Powered, Is.True));
        return radio;
    }

    private HandheldRadioUiState State(NetEntity radio) =>
        SEntMan.System<HandheldRadioSystem>().GetState(ToServer(radio));

    private async Task TuneNext(NetEntity radio)
    {
        var next = 0;
        await Server.WaitAssertion(() => next = State(radio).Frequency + 1);
        await SendBui(Key, new HandheldRadioTuneMessage(next), radio);
        await RunTicks(30);
        await Server.WaitAssertion(() => Assert.That(State(radio).Frequency, Is.EqualTo(next)));
    }

    private void Speak(NetEntity radio, string text) =>
        SEntMan.EventBus.RaiseLocalEvent(ToServer(radio), new ListenEvent(text, SPlayer, "TauCetiBasic"));

    // Read the same tick-state/message pairs as the engine's replay loader, but do not enter playback.
    // The in-memory archive includes both global Radio and locally relayed speaker chat.
    private static List<ChatMessage> ReadChatMessages(
        VirtualWritableDirProvider directory, ResPath path, IRobustSerializer serializer)
    {
        var result = new List<ChatMessage>();
        using var recording = directory.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        // VirtualFileStream reports its underlying position as Length. ZipArchive needs a
        // correct, stable length for random access, so read the finished recording sequentially.
        using var archiveBytes = new MemoryStream();
        var copyBuffer = new byte[81920];
        int copied;
        while ((copied = recording.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
            archiveBytes.Write(copyBuffer, 0, copied);
        archiveBytes.Position = 0;

        using var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Read);
        for (var index = 0; ; index++)
        {
            var name = ReplayConstants.ReplayZipFolder /
                       new ResPath($"{ReplayConstants.DataFilePrefix}{index}.{ReplayConstants.Ext}");
            if (archive.GetEntry(name.ToString()) is not { } entry)
                break;

            using var block = entry.Open();
            var sizeBytes = new byte[4];
            block.ReadExactly(sizeBytes);
            using var decompressor = new ZStdDecompressStream(block, false);
            using var buffer = new MemoryStream(BitConverter.ToInt32(sizeBytes));
            decompressor.CopyTo(buffer);
            buffer.Position = 0;
            while (buffer.Position < buffer.Length)
            {
                serializer.DeserializeDirect(buffer, out GameState _);
                serializer.DeserializeDirect(buffer, out ReplayMessage messages);
                foreach (var item in messages.Messages)
                {
                    if (item is ChatMessage chat)
                        result.Add(chat);
                }
            }
        }

        return result;
    }
}
