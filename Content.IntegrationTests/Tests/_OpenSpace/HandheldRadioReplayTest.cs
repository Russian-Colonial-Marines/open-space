#nullable enable
using System.IO;
using System.IO.Compression;
using Content.IntegrationTests.Tests._Arcane;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Server.Radio;
using Content.OpenSpace.Shared.Radio;
using Content.Shared.Chat;
using Content.Shared.Speech;
using Robust.Shared;
using Robust.Shared.ContentPack;
using Robust.Shared.GameStates;
using Robust.Shared.Replays;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class HandheldRadioReplayTest : InteractionTest
{
    private const HandheldRadioUiKey Key = HandheldRadioUiKey.Key;

    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task PrivateSubfrequenciesAreOmittedFromSharedRadioReplay()
    {
        const string commonDefault = "Replay common default transmission";
        const string securityDefault = "Replay security default transmission";
        const string syndicateDefault = "Replay syndicate default transmission";
        const string commonAlternative = "Replay public alternative transmission";
        const string securityPrivate = "Replay private security transmission";
        const string syndicatePrivate = "Replay private syndicate transmission";
        const string recordingName = "handheld-radio-privacy";

        var ordinary = await OpenPoweredRadio("RadioHandheld");
        var security = await OpenPoweredRadio("RadioHandheldSecurity");
        var securityListener = await OpenPoweredRadio("RadioHandheldSecurity");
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
            await TuneNext(security);
            await TuneNext(securityListener);
            await TuneNext(syndicate);
            await Server.WaitAssertion(() =>
            {
                var listener = SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(securityListener));
                listener.ExpectedSource = ToServer(security);
                Speak(ordinary, commonAlternative);
                Speak(security, securityPrivate);
                Assert.That(listener.Messages, Has.Count.EqualTo(1), "Replay privacy must not block live delivery.");
                Speak(syndicate, syndicatePrivate);
            });
            await RunTicks(10);

            await Server.WaitPost(() => recorder.StopRecording());
            await recorder.WaitWriteTasks();
            await Server.WaitAssertion(() =>
            {
                var messages = ReadRadioMessages(directory, path, serializer);
                Assert.That(messages, Does.Contain(commonDefault));
                Assert.That(messages, Does.Contain(securityDefault));
                Assert.That(messages, Does.Contain(syndicateDefault));
                Assert.That(messages, Does.Contain(commonAlternative));
                Assert.That(messages, Does.Not.Contain(securityPrivate));
                Assert.That(messages, Does.Not.Contain(syndicatePrivate));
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
    // The test uses an in-memory archive and checks only global Radio messages, not audible local speech.
    private static HashSet<string> ReadRadioMessages(
        VirtualWritableDirProvider directory, ResPath path, IRobustSerializer serializer)
    {
        var result = new HashSet<string>();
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
                    if (item is ChatMessage { Channel: ChatChannel.Radio } chat)
                        result.Add(chat.Message);
                }
            }
        }

        return result;
    }
}
