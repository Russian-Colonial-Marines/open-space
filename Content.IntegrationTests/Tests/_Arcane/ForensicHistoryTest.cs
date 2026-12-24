#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.DetectiveBoard;
using Content.Arcane.Client.Forensics;
using Content.Arcane.Server.Forensics;
using Content.Arcane.Shared.Forensics;
using Content.Arcane.Shared.DetectiveBoard;
using Content.Client.UserInterface.Controls;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Power.EntitySystems;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Reagent;
using Content.Shared._Arcane.Forensics;
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Forensics;
using Content.Shared.Forensics.Components;
using Content.Shared.Lathe;
using Content.Shared.Paper;
using Content.Shared.Power;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stunnable;
using Content.Shared.Verbs;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ForensicHistoryTest : InteractionTest
{
    [TestCase("ArcaneFingerprintLift", ForensicSourceKind.FingerprintLift)]
    [TestCase("ArcaneFiberCollector", ForensicSourceKind.FiberCollector)]
    [TestCase("ArcaneBloodSwab", ForensicSourceKind.BloodSwab)]
    public async Task FieldCollectorsPreserveOnlyTheirOwnKind(string prototype, ForensicSourceKind kind)
    {
        var tool = ToServer(await PlaceInHands(prototype));
        var target = ToServer(await SpawnTarget("Wrench"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<ArcaneCollectedSampleComponent>(tool), Is.False);
            var forensics = SEntMan.EnsureComponent<ForensicsComponent>(target);
            forensics.Fingerprints.Add("AB?C????");
            forensics.Fibers.Add("navy fabric");
            forensics.Residues.Add("soap residue");
            forensics.DNAs.Add(("training-DNA", Server.ResolveDependency<IGameTiming>().CurTime));
        });

        await Interact(awaitDoAfters: false);
        await RunTicks(15);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<ArcaneCollectedSampleComponent>(tool), Is.False));
        await RunTicks(160);
        await Server.WaitAssertion(() =>
        {
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(tool).Sample;
            Assert.That(sample, Is.Not.Null);
            Assert.That(sample!.Summary.Kind, Is.EqualTo(kind));
            Assert.That(sample.Summary.SampleId, Is.Positive);
            Assert.That(sample.Fingerprints.Length, Is.EqualTo(kind == ForensicSourceKind.FingerprintLift ? 1 : 0));
            Assert.That(sample.Fibers.Length, Is.EqualTo(kind == ForensicSourceKind.FiberCollector ? 1 : 0));
            Assert.That(sample.Residues.Length, Is.EqualTo(kind == ForensicSourceKind.FiberCollector ? 1 : 0));
            if (kind == ForensicSourceKind.FiberCollector)
                Assert.That(sample.Summary.Present, Is.EqualTo(ForensicTraceTypes.Fibers | ForensicTraceTypes.Residues));
            Assert.That(sample.Dna.Length, Is.EqualTo(kind == ForensicSourceKind.BloodSwab ? 1 : 0));
            SEntMan.DeleteEntity(target);
            Assert.That(sample.Summary.Subject, Is.Not.Empty);
        });

        if (kind != ForensicSourceKind.FiberCollector)
            return;

        var boardNet = await SpawnTarget("ArcaneDetectiveBoard");
        var board = ToServer(boardNet);
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Field evidence"), boardNet);
        var folderNet = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            var folder = containers.GetContainer(board, DetectiveBoardComponent.CasesContainer).ContainedEntities.Single();
            folderNet = SEntMan.GetNetEntity(folder);
        });
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet), boardNet);
        ForensicSampleIdentity? identity = null;
        await Server.WaitAssertion(() =>
        {
            var data = SEntMan.GetComponent<DetectiveCaseComponent>(SEntMan.GetEntity(folderNet));
            Assert.That(data.Cards.Values.Single().Item, Is.EqualTo(tool));
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(tool).Sample;
            Assert.That(sample, Is.Not.Null);
            identity = sample!.Summary.IdentifySample();
        });
        await AssertNoRawTraceInViewer();

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, folderNet), boardNet);
        await CloseBui(DetectiveBoardKey.Key, boardNet);
        await Server.WaitPost(() => SUiSys.OpenUi(SEntMan.GetEntity(folderNet), DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await AssertNoRawTraceInViewer();

        async Task AssertNoRawTraceInViewer()
        {
            await Client.WaitPost(() =>
            {
                Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
                window!.RequestOpen(1);
            });
            await RunTicks(15);
            await Pair.RunUntilSynced();
            await Client.WaitAssertion(() =>
            {
                var viewer = UiMan.WindowRoot.Children.OfType<FancyWindow>()
                    .Single(w => w is not DetectiveBoardWindow && w.IsOpen);
                var descriptions = TraceLabels(viewer).Select(x => x.GetMessage() ?? "").ToArray();
                Assert.That(descriptions, Has.Some.EqualTo(ForensicReportText.DescribeSample(identity!)));
                Assert.That(descriptions, Has.None.Contain("navy fabric"));
                Assert.That(descriptions, Has.None.Contain("soap residue"));
                viewer.Close();
            });
        }

        static IEnumerable<RichTextLabel> TraceLabels(Control root)
        {
            if (root is RichTextLabel label)
                yield return label;

            foreach (var child in root.Children)
            {
                foreach (var nested in TraceLabels(child))
                    yield return nested;
            }
        }
    }

    [Test]
    public async Task ResiduesAloneCanBeAnalyzedAndPrintedFromAStrip()
    {
        var strip = await PlaceInHands("ArcaneFiberCollector");
        var target = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(target).Residues.Add("soap residue"));
        await Interact();
        await Drop();

        var scannerNet = await PlaceInHands("ArcaneAdvancedForensicScanner");
        var scanner = ToServer(scannerNet);
        await Interact(strip, TargetCoords);
        var id = 0;
        await Server.WaitAssertion(() =>
        {
            var entry = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Single();
            Assert.That(entry.Summary.Present, Is.EqualTo(ForensicTraceTypes.Residues));
            Assert.That(entry.Summary.Analyzed, Is.True);
            Assert.That(entry.Residues.Single(), Is.EqualTo("soap residue"));
            id = entry.Summary.Id;
        });
        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, id), scannerNet);
        await Server.WaitAssertion(() => Assert.That(Reports().Single().Content, Does.Contain("soap residue")));
    }

    [Test]
    public async Task SoapAndSpaceCleanerLeaveOnlyTheirLatestUnexpiredForensicTrace()
    {
        var target = ToServer(await SpawnTarget("Wrench"));
        await PlaceInHands("Soap");
        await Server.WaitPost(() =>
        {
            var evidence = SEntMan.EnsureComponent<ForensicsComponent>(target);
            evidence.Fingerprints.Add("old-print");
            evidence.Residues.Add("unrelated-residue");
        });

        await Interact();
        await Server.WaitAssertion(() =>
        {
            var evidence = SEntMan.GetComponent<ForensicsComponent>(target);
            var active = SEntMan.System<ArcaneForensicCleaningSystem>().GetActiveTrace(target);
            var component = SEntMan.GetComponent<ArcaneForensicCleaningTraceComponent>(target);
            var now = Server.ResolveDependency<IGameTiming>().CurTime;
            Assert.That(evidence.Fingerprints, Is.Empty);
            Assert.That(evidence.Residues, Is.EquivalentTo(new[] { "unrelated-residue" }));
            Assert.That(active, Is.EqualTo(ForensicCleaningAgent.Soap));
            Assert.That(component.ExpiresAt - now, Is.GreaterThan(TimeSpan.FromMinutes(4)));
            Assert.That(component.ExpiresAt - now, Is.LessThanOrEqualTo(TimeSpan.FromMinutes(5)));

            var reaction = SEntMan.System<ReactiveSystem>();
            var cleaner = new ReagentQuantity("SpaceCleaner", 1);
            // Without prints, touching the object with cleaner must not replace the soap mark.
            reaction.ReactionEntity(target, ReactionMethod.Touch, cleaner);
            Assert.That(SEntMan.System<ArcaneForensicCleaningSystem>().GetActiveTrace(target), Is.EqualTo(ForensicCleaningAgent.Soap));
            evidence.Fingerprints.Add("new-print");
            reaction.ReactionEntity(target, ReactionMethod.Touch, cleaner);
            Assert.That(evidence.Fingerprints, Is.Empty);
            Assert.That(SEntMan.System<ArcaneForensicCleaningSystem>().GetActiveTrace(target), Is.EqualTo(ForensicCleaningAgent.SpaceCleaner));
            Assert.That(component.ExpiresAt - now, Is.EqualTo(TimeSpan.FromMinutes(3)));
        });

        await Drop();
        var strip = ToServer(await PlaceInHands("ArcaneFiberCollector"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(strip).Sample;
            Assert.That(sample.Cleaner, Is.EqualTo(ForensicCleaningAgent.SpaceCleaner));
            Assert.That(sample.Fingerprints, Is.Empty);
            var trace = SEntMan.GetComponent<ArcaneForensicCleaningTraceComponent>(target);
            trace.ExpiresAt = Server.ResolveDependency<IGameTiming>().CurTime;
            Assert.That(SEntMan.System<ArcaneForensicCleaningSystem>().GetActiveTrace(target), Is.EqualTo(ForensicCleaningAgent.None));
            Assert.That(sample.Cleaner, Is.EqualTo(ForensicCleaningAgent.SpaceCleaner));
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(target).Residues, Does.Contain("unrelated-residue"));
        });
    }

    [TestCase(12)]
    [TestCase(13)]
    public async Task FingerprintSampleDisclosesTruncationInViewerAndPrintout(int traceCount)
    {
        var film = await PlaceInHands("ArcaneFingerprintLift");
        var target = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() =>
        {
            var evidence = SEntMan.EnsureComponent<ForensicsComponent>(target);
            evidence.Fingerprints.Clear();
            for (var i = 0; i < traceCount; i++)
                evidence.Fingerprints.Add($"lift-test-trace-{i}");
        });
        await Interact();
        await Drop();

        var scannerNet = await PlaceInHands("ArcaneAdvancedForensicScanner");
        var scanner = ToServer(scannerNet);
        await Interact(film, TargetCoords);
        await Pair.RunUntilSynced();
        var id = 0;
        var truncated = traceCount > 12;
        await Server.WaitAssertion(() =>
        {
            var entry = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Single();
            id = entry.Summary.Id;
            Assert.That(entry.Summary.Truncated, Is.EqualTo(truncated));
            Assert.That(entry.Fingerprints, Has.Length.EqualTo(12));
        });
        await Client.WaitAssertion(() =>
        {
            var report = GetControlFromField<BoxContainer>("_report", GetWindow<ArcaneForensicHistoryWindow>());
            var warning = Client.ResolveDependency<ILocalizationManager>().GetString("arcane-forensic-traces-truncated");
            Assert.That(report.Children.OfType<RichTextLabel>().Any(label => label.GetMessage() == warning),
                Is.EqualTo(truncated));
        });

        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, id), scannerNet);
        await Server.WaitAssertion(() =>
        {
            var warning = Server.ResolveDependency<ILocalizationManager>().GetString("arcane-forensic-traces-truncated");
            Assert.That(Reports().Single().Content.Contains(warning), Is.EqualTo(truncated));
        });
    }

    [Test]
    public async Task SelectAndPrintOldScanAfterScanningSomethingElse()
    {
        var firstTool = await PlaceInHands("ArcaneFingerprintLift");
        var first = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(first).Fingerprints.Add("first-test-print"));
        await Interact();
        await Drop();

        var secondTool = await PlaceInHands("ArcaneFiberCollector");
        var second = ToServer(await SpawnTarget("Crowbar"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(second).Fibers.Add("second-test-fiber"));
        await Interact();
        await Drop();

        var scannerNet = await PlaceInHands("ArcaneAdvancedForensicScanner");
        var scanner = ToServer(scannerNet);
        var secondScanner = ToServer(await Spawn("ForensicScanner"));
        await Interact(firstTool, TargetCoords);
        await Interact(secondTool, TargetCoords);
        await Interact(secondTool, TargetCoords); // Same sample still has just one analyzed entry.

        var oldId = 0;
        var version = 0;
        await Server.WaitAssertion(() =>
        {
            var history = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner);
            Assert.That(history.Entries, Has.Count.EqualTo(2));
            Assert.That(history.Entries[0].Fibers, Does.Contain("second-test-fiber"));
            Assert.That(history.Entries[1].Fingerprints, Does.Contain("first-test-print"));
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(secondScanner).Entries, Is.Empty);
            oldId = history.Entries[1].Summary.Id;
            version = history.Version;
        });

        // The previous entry cannot be printed while the newly scanned entry is selected.
        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, oldId), scannerNet);
        await Server.WaitAssertion(() => Assert.That(Reports(), Is.Empty));

        var historyWindow = GetWindow<ArcaneForensicHistoryWindow>();
        var entries = GetControlFromField<BoxContainer>("_entries", historyWindow);

        // Cancel a real client BUI selection before it reaches the history handler.
        // Nothing acknowledges that click; the client must recover on its own.
        await Server.WaitAssertion(() =>
        {
            SEntMan.EnsureComponent<StunnedComponent>(SPlayer);
            Assert.That(SEntMan.System<ActionBlockerSystem>().CanInteract(SPlayer, scanner), Is.False);
        });
        await ClickControl(entries.Children.OfType<Button>().Last());
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(scanner, ForensicScannerUiKey.Key, SPlayer), Is.True);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Viewers[SPlayer].Selected,
                Is.Not.EqualTo(oldId));
            SEntMan.RemoveComponent<StunnedComponent>(SPlayer);
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(GetWindow<ArcaneForensicHistoryWindow>(), Is.SameAs(historyWindow));
            Assert.That(entries.Children.OfType<Button>().Last().Pressed, Is.False);
            Assert.That(GetControlFromField<Button>("_print", historyWindow).Disabled, Is.True);

            // A response for another request cannot alter the list or release the lock.
            historyWindow.UpdateHistory(new ForensicHistoryView(version, [], null, microscope: false,
                canAnalyze: false, selectionRequest: int.MaxValue));
            Assert.That(entries.ChildCount, Is.EqualTo(2));
            Assert.That(GetControlFromField<Button>("_print", historyWindow).Disabled, Is.True);
        });

        // Advance simulation time until the bounded, read-only resync has a reply.
        await Pair.RunSeconds(2f);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(GetWindow<ArcaneForensicHistoryWindow>(), Is.SameAs(historyWindow));
            Assert.That(entries.Children.OfType<Button>().Last().Pressed, Is.False);
            Assert.That(GetControlFromField<Button>("_print", historyWindow).Disabled, Is.False);
        });
        await ClickControl(entries.Children.OfType<Button>().Last());
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(entries.Children.OfType<Button>().Last().Pressed, Is.True);
            Assert.That(GetControlFromField<Button>("_print", historyWindow).Disabled, Is.False);
        });
        await Server.WaitAssertion(() =>
        {
            var history = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner);
            Assert.That(history.Viewers[SPlayer].Selected, Is.EqualTo(oldId));
        });

        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, oldId), scannerNet);
        await Server.WaitAssertion(() =>
        {
            var report = Reports().Single();
            Assert.That(report.Content, Does.Contain("first-test-print").And.Not.Contain("second-test-fiber"));
        });

        await Task.Delay(150);
        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Clear, version: version - 1), scannerNet);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Count, Is.EqualTo(2)));
        await Task.Delay(150);
        await ClickControl<ArcaneForensicHistoryWindow>("_clear");
        await Client.WaitAssertion(() =>
        {
            var window = GetWindow<ArcaneForensicHistoryWindow>();
            Assert.That(GetControlFromField<Button>("_cancel", window).VisibleInTree, Is.True);
            Assert.That(GetControlFromField<Button>("_confirm", window).VisibleInTree, Is.True);
        });
        await ClickControl<ArcaneForensicHistoryWindow>("_cancel");
        await Client.WaitAssertion(() => Assert.That(
            GetControlFromField<Button>("_confirm", GetWindow<ArcaneForensicHistoryWindow>()).VisibleInTree, Is.False));
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Count, Is.EqualTo(2)));
        await ClickControl<ArcaneForensicHistoryWindow>("_clear");
        await ClickControl<ArcaneForensicHistoryWindow>("_confirm");
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries, Is.Empty);
            Assert.That(Reports().Single().Content, Does.Contain("first-test-print"));
        });
    }

    [TestCase("ForensicScanner", false)]
    [TestCase("ForensicScanner", true)]
    [TestCase("ArcaneAdvancedForensicScanner", false)]
    [TestCase("ArcaneAdvancedForensicScanner", true)]
    public async Task RawSurfaceReportsOnlyPresenceAndNeitherPrintPathWorks(string prototype, bool useVerb)
    {
        var scannerNet = await PlaceInHands(prototype);
        var scanner = ToServer(scannerNet);
        var surface = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() =>
        {
            var raw = SEntMan.EnsureComponent<ForensicsComponent>(surface);
            raw.Fingerprints.Add("secret-raw-print");
            raw.Fibers.Add("secret-raw-fiber");
            raw.DNAs.Add(("secret-raw-dna", Server.ResolveDependency<IGameTiming>().CurTime));
            raw.Residues.Add("secret-raw-residue");
        });
        if (useVerb)
        {
            await Server.WaitPost(() =>
            {
                var verbs = SEntMan.System<SharedVerbSystem>();
                var expected = Server.ResolveDependency<ILocalizationManager>().GetString("forensic-scanner-verb-text");
                var action = verbs.GetLocalVerbs(surface, SPlayer, typeof(UtilityVerb)).Single(v => v.Text == expected);
                verbs.ExecuteVerb(action, SPlayer, surface);
            });
            await RunTicks(15);
            await AwaitDoAfters();
        }
        else
        {
            await Interact();
        }
        var scanId = 0;
        await Server.WaitAssertion(() =>
        {
            var entry = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Single();
            scanId = entry.Summary.Id;
            Assert.That(entry.Summary.Analyzed, Is.False);
            Assert.That(entry.Summary.Present, Is.EqualTo(ForensicTraceTypes.Fingerprints | ForensicTraceTypes.Fibers |
                ForensicTraceTypes.Dna | ForensicTraceTypes.Residues));
            Assert.That(entry.Fingerprints.Length + entry.Fibers.Length + entry.Dna.Length + entry.Residues.Length, Is.Zero);
        });

        await Client.WaitAssertion(() =>
        {
            var scannerData = CEntMan.GetComponent<ForensicScannerComponent>(CEntMan.GetEntity(scannerNet));
            Assert.That(scannerData.Fingerprints, Is.Empty);
            Assert.That(scannerData.Fibers, Is.Empty);
            Assert.That(scannerData.DNAs, Is.Empty);
            Assert.That(scannerData.SolutionDNAs, Is.Empty);
        });

        await SendBui(ForensicScannerUiKey.Key, new ForensicScannerPrintMessage(), scannerNet);
        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, scanId), scannerNet);
        await Server.WaitAssertion(() => Assert.That(Reports(), Is.Empty));
    }

    [TestCase("ForensicScanner", false)]
    [TestCase("ArcaneAdvancedForensicScanner", true)]
    public async Task ASealedSampleIsNeverAnalyzedAndFieldScannerCannotAnalyzeAnOpenOne(string prototype, bool readsOpenSample)
    {
        var tool = await PlaceInHands("ArcaneFingerprintLift");
        var original = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(original).Fingerprints.Add("captured-trace"));
        await Interact();
        await Drop();

        var scannerNet = await PlaceInHands(prototype);
        var scanner = ToServer(scannerNet);
        var toolServer = ToServer(tool);
        var bagNet = await SpawnTarget("ArcaneEvidenceBag");
        var bag = ToServer(bagNet);
        await Server.WaitPost(() => Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(bag,
            Content.Arcane.Shared.EvidenceHandling.ArcaneEvidenceBagComponent.EvidenceSlot, toolServer, SPlayer), Is.True));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(toolServer);
            Assert.That(sample.Analyzed, Is.False, "A sealed sample cannot be analyzed by either scanner.");
            var survey = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Single();
            Assert.That(survey.Summary.Package, Is.Not.Null);
            Assert.That(survey.Summary.Present, Is.EqualTo(ForensicTraceTypes.Fingerprints));
            Assert.That(survey.Fingerprints, Is.Empty);
            SEntMan.System<Content.Server.Destructible.DestructibleSystem>().DestroyEntity(bag);
        });
        await Pair.RunUntilSynced();
        await Interact(tool, TargetCoords);
        await Server.WaitAssertion(() =>
        {
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(toolServer);
            var scan = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries[0];
            Assert.That(scan.Summary.Analyzed, Is.EqualTo(readsOpenSample));
            Assert.That(sample.Analyzed, Is.EqualTo(readsOpenSample));
            Assert.That(scan.Fingerprints, Has.Length.EqualTo(readsOpenSample ? 1 : 0));
        });
    }

    [Test]
    public async Task MicroscopeKeepsOriginalAndRejectsRemovedOrWrongSample()
    {
        var collector = ToServer(await PlaceInHands("ArcaneFiberCollector"));
        var objectTarget = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(objectTarget).Fibers.Add("original fiber"));
        await Interact();
        var microscopeNet = await SpawnTarget("ArcaneForensicMicroscope");
        var microscope = ToServer(microscopeNet);
        var slots = SEntMan.System<ItemSlotsSystem>();
        var id = ArcaneForensicMicroscopeComponent.SampleSlot;
        var sampleId = 0;
        await Server.WaitPost(() =>
        {
            SEntMan.System<PowerReceiverSystem>().SetNeedsPower(microscope, false);
            var junk = SEntMan.SpawnAtPosition("Wrench", SEntMan.GetComponent<TransformComponent>(microscope).Coordinates);
            Assert.That(slots.TryInsert(microscope, id, junk, SPlayer), Is.False);
        });
        await Interact();
        await Server.WaitAssertion(() => Assert.That(slots.GetItemOrNull(microscope, id), Is.EqualTo(collector)));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(microscope, ForensicScannerUiKey.Key, SPlayer), Is.True);
            Assert.That(SEntMan.System<PowerReceiverSystem>().IsPowered(microscope), Is.True);
            Assert.That(SEntMan.GetComponent<TransformComponent>(microscope).Anchored, Is.True);
            sampleId = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(collector).Sample.Summary.SampleId;
            Assert.That(sampleId, Is.Positive);
        });
        await SendBui(ForensicScannerUiKey.Key,
            new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: sampleId), microscopeNet);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(microscope).Analyzing, Is.True));
        await RunTicks(210);
        await Server.WaitAssertion(() =>
        {
            var history = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(microscope);
            Assert.That(history.Entries.Single().Fibers, Does.Contain("original fiber"));
            Assert.That(slots.GetItemOrNull(microscope, id), Is.EqualTo(collector));
        });
        await SendBui(ForensicScannerUiKey.Key,
            new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: sampleId), microscopeNet);
        await Server.WaitPost(() => Assert.That(slots.TryEject(microscope, id, SPlayer, out _), Is.True));
        await RunTicks(210);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(microscope);
            Assert.That(state.Analyzing, Is.False);
            Assert.That(state.MeasuredSample, Is.Null);
            Assert.That(SEntMan.EntityExists(collector), Is.True);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(microscope).Entries.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task MicroscopeRejectsSwappedSampleAndClosesOnlyTheBlockedViewer()
    {
        var first = ToServer(await PlaceInHands("ArcaneFiberCollector"));
        var source = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(source).Fibers.Add("test fiber"));
        await Interact();
        await Drop();
        var second = ToServer(await PlaceInHands("ArcaneFiberCollector"));
        await Interact();
        await Drop();
        var scope = ToServer(await SpawnTarget("ArcaneForensicMicroscope"));
        const ForensicScannerUiKey key = ForensicScannerUiKey.Key;
        const string slot = ArcaneForensicMicroscopeComponent.SampleSlot;
        EntityUid observer = default;
        await Server.WaitAssertion(() =>
        {
            SEntMan.System<PowerReceiverSystem>().SetNeedsPower(scope, false);
            var slots = SEntMan.System<ItemSlotsSystem>();
            Assert.That(slots.TryInsert(scope, slot, first, SPlayer), Is.True);
            observer = SEntMan.SpawnAtPosition(PlayerPrototype, SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SUiSys.TryOpenUi(scope, key, observer), Is.True);
            var oldId = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(first).Sample.Summary.SampleId;
            var stale = new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: oldId)
                { Actor = observer, UiKey = key };
            Assert.That(slots.TryEject(scope, slot, SPlayer, out _), Is.True);
            Assert.That(slots.TryInsert(scope, slot, second, SPlayer), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(scope, stale);
            Assert.That(SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(scope).Analyzing, Is.False);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scope).Entries, Is.Empty);
            Assert.That(SUiSys.TryOpenUi(scope, key, SPlayer), Is.True);
        });
        await Pair.RunUntilSynced();
        await RunTicks(15);
        await ClickControl<ArcaneForensicHistoryWindow>("_analyze");
        await RunTicks(15);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(scope);
            Assert.That(state.Analyzing, Is.True);
            Assert.That(state.MeasuredSample, Is.EqualTo(second));
            SEntMan.EnsureComponent<StunnedComponent>(SPlayer);
            Assert.That(SEntMan.System<ActionBlockerSystem>().CanInteract(SPlayer, scope), Is.False);
        });
        await RunTicks(15);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(scope);
            Assert.That(state.Analyzing, Is.False);
            Assert.That(state.MeasuredSample, Is.Null);
            Assert.That(SEntMan.System<ItemSlotsSystem>().GetItemOrNull(scope, slot), Is.EqualTo(second));
            Assert.That(SEntMan.GetComponent<ArcaneCollectedSampleComponent>(second).Analyzed, Is.False);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scope).Entries, Is.Empty);
            Assert.That(SUiSys.IsUiOpen(scope, key, SPlayer), Is.False);
            Assert.That(SUiSys.IsUiOpen(scope, key, observer), Is.True);
        });
        await Client.WaitAssertion(() =>
            Assert.That(TryFindWindow<ArcaneForensicHistoryWindow>(out _), Is.False));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<SharedStunSystem>().TryUnstun(SPlayer), Is.True);
            Assert.That(SEntMan.System<ActionBlockerSystem>().CanInteract(SPlayer, scope), Is.True);
            Assert.That(SUiSys.TryOpenUi(scope, key, SPlayer), Is.True);
        });

        await Pair.RunUntilSynced();
        // Reopening the window replicates separately from its history snapshot. Advance both
        // peers while the reopened BUI requests its initial history (500 ms retry interval).
        var analyzeEnabled = false;
        for (var tick = 0; tick < 90 && !analyzeEnabled; tick += 5)
        {
            await RunTicks(5);
            await Client.WaitPost(() => analyzeEnabled =
                TryFindWindow<ArcaneForensicHistoryWindow>(out var window) &&
                !GetControlFromField<Button>("_analyze", window).Disabled);
        }

        Assert.That(analyzeEnabled, Is.True, "The reopened microscope did not enable analysis of its original sample.");
        await ClickControl<ArcaneForensicHistoryWindow>("_analyze");
        await RunTicks(15);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(scope);
            Assert.That(state.Analyzing, Is.True);
            Assert.That(state.MeasuredSample, Is.EqualTo(second));
        });
        await RunTicks(210);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(scope);
            var sample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(second);
            var entry = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scope).Entries.Single();
            Assert.That(state.Analyzing, Is.False);
            Assert.That(state.MeasuredSample, Is.Null);
            Assert.That(SEntMan.System<ItemSlotsSystem>().GetItemOrNull(scope, slot), Is.EqualTo(second));
            Assert.That(sample.Analyzed, Is.True);
            Assert.That(entry.Summary.Analyzed, Is.True);
            Assert.That(entry.Summary.SampleId, Is.EqualTo(sample.Sample.Summary.SampleId));
            Assert.That(entry.Fibers, Does.Contain("test fiber"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MicroscopeCanBeReanchoredWithAWrench(bool onTable)
    {
        if (onTable)
        {
            var table = ToServer(await Spawn("Table"));
            await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TransformComponent>(table).Anchored, Is.True));
        }

        var microscope = ToServer(await SpawnTarget("ArcaneForensicMicroscope"));
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TransformComponent>(microscope).Anchored, Is.True));

        await InteractUsing(Wrench);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TransformComponent>(microscope).Anchored, Is.False));

        await Interact();
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<TransformComponent>(microscope).Anchored, Is.True));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task InterruptedMicroscopeAllowsInstantRetryAndClosesWhenUnanchored(bool deleteOperator)
    {
        var strip = ToServer(await PlaceInHands("ArcaneFiberCollector"));
        var source = ToServer(await SpawnTarget("Wrench"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(source).Residues.Add("soap"));
        await Interact();
        var net = await SpawnTarget("ArcaneForensicMicroscope");
        var microscope = ToServer(net);
        const ForensicScannerUiKey key = ForensicScannerUiKey.Key;
        var sampleId = 0;
        await Server.WaitPost(() => SEntMan.System<PowerReceiverSystem>().SetNeedsPower(microscope, false));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var actor = SEntMan.SpawnAtPosition(PlayerPrototype, SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SUiSys.TryOpenUi(microscope, key, actor), Is.True);
            sampleId = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(strip).Sample.Summary.SampleId;
            var request = new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: sampleId)
                { Actor = actor, UiKey = key };
            SEntMan.EventBus.RaiseLocalEvent(microscope, request);
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(microscope);
            Assert.That(state.Analyzing, Is.True);
            Assert.That(state.MeasuredSample, Is.EqualTo(strip));
            if (!deleteOperator)
            {
                var loss = new PowerChangedEvent(false, 0);
                SEntMan.EventBus.RaiseLocalEvent(microscope, ref loss);
                Assert.That(state.Analyzing, Is.False);
            }

            SEntMan.DeleteEntity(actor);
        });
        await RunTicks(3);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(microscope);
            Assert.That(state.Analyzing, Is.False);
            Assert.That(state.MeasuredSample, Is.Null);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(microscope).Entries, Is.Empty);
            Assert.That(SEntMan.GetComponent<ArcaneCollectedSampleComponent>(strip).Analyzed, Is.False);
            state.AnalyzeDelay = TimeSpan.Zero;
            Assert.That(SUiSys.TryOpenUi(microscope, key, SPlayer), Is.True);
        });
        await Pair.RunUntilSynced();
        await SendBui(key, new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: sampleId), net);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ArcaneForensicMicroscopeComponent>(microscope);
            Assert.That(state.Analyzing, Is.False);
            Assert.That(state.MeasuredSample, Is.Null);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(microscope).Entries.Single().Residues,
                Does.Contain("soap"));
            Assert.That(SEntMan.System<ItemSlotsSystem>().GetItemOrNull(microscope,
                ArcaneForensicMicroscopeComponent.SampleSlot), Is.EqualTo(strip));
            SEntMan.System<SharedTransformSystem>().Unanchor(microscope);
            Assert.That(SEntMan.GetComponent<TransformComponent>(microscope).Anchored, Is.False);
        });
        await RunTicks(15);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(microscope, key, SPlayer), Is.False);
            Assert.That(SUiSys.TryOpenUi(microscope, key, SPlayer), Is.False);
            Assert.That(SEntMan.GetComponent<ArcaneForensicHistoryComponent>(microscope).Viewers, Is.Empty);
        });
    }

    [Test]
    public async Task BasicSuppliesAreStaticAndAdvancedScannerIsResearchable()
    {
        await Server.WaitAssertion(() =>
        {
            var fab = SEntMan.SpawnAtPosition("SecurityTechFab", SEntMan.GetCoordinates(PlayerCoords));
            var lathe = SEntMan.GetComponent<LatheComponent>(fab);
            var fabricator = SEntMan.System<SharedLatheSystem>();
            var basic = new HashSet<ProtoId<LatheRecipePrototype>>();
            var advanced = new HashSet<ProtoId<LatheRecipePrototype>>();
            fabricator.AddRecipesFromPacks(basic, lathe.StaticPacks);
            fabricator.AddRecipesFromPacks(advanced, lathe.DynamicPacks);
            Assert.That(basic.Select(r => r.Id), Does.Contain("ArcaneFingerprintLift").And.Contain("ArcaneFiberCollector").And.Contain("ArcaneBloodSwab"));
            Assert.That(basic.Select(r => r.Id), Does.Not.Contain("ArcaneAdvancedForensicScanner"));
            Assert.That(advanced.Select(r => r.Id), Does.Contain("ArcaneAdvancedForensicScanner"));

            var crate = SEntMan.SpawnAtPosition("ArcaneCrateForensicLab", SEntMan.GetCoordinates(PlayerCoords));
            var inventory = SEntMan.System<SharedContainerSystem>().GetContainer(crate, "entity_storage");
            var supplies = inventory.ContainedEntities.Select(item =>
                SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID);
            Assert.That(supplies, Is.EquivalentTo(new[]
                { "ArcaneForensicMicroscopeFlatpack", "ArcaneForensicFieldKit", "ArcaneForensicFieldKit", "ArcaneBoxEvidenceBag" }));

        });
    }

    private PaperComponent[] Reports()
        => SEntMan.EntityQuery<PaperComponent, MetaDataComponent>()
            .Where(item => item.Item2.EntityPrototype?.ID == "ForensicReportPaper").Select(item => item.Item1).ToArray();
}
