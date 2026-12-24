using System.Linq;
using Content.Arcane.Client.Botany;
using Content.Arcane.Shared.Botany;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Trauma.Client.Botany.PlantAnalyzer.UI;
using Content.Trauma.Shared.Botany.PlantAnalyzer;
using Robust.Client.UserInterface.Controls;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class PlantAnalyzerReportTest : InteractionTest
{
    public override async Task DoTeardown()
    {
        TestContext.Out.WriteLine(TestContext.CurrentContext.Result.Message);
        TestContext.Out.WriteLine(TestContext.CurrentContext.Result.StackTrace);
        await base.DoTeardown();
    }

    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task EmptyAndOccupiedTrayUpdateThroughRealScanAndUi()
    {
        var trayNet = await SpawnTarget("hydroponicsTray");
        var tray = SEntMan.GetEntity(trayNet);
        var analyzerNet = await PlaceInHands("PlantAnalyzerDebug");
        var analyzer = SEntMan.GetEntity(analyzerNet);
        await Server.WaitAssertion(() =>
        {
            var solutions = Server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(tray, "soil", out var solution), Is.True);
            Assert.That(solutions.TryAddReagent(solution!.Value, "RobustHarvest", FixedPoint2.New(2)), Is.True);
        });
        await Interact();
        await Pair.RunTicksSync(10);

        await Server.WaitAssertion(() =>
        {
            var state = Report(analyzer);
            Assert.That(state.Plant, Is.Null);
            Assert.That(state.Tray, Is.Not.Null);
            Assert.That(state.Tray!.Reagents.Single(r => r.Reagent == "RobustHarvest").Quantity,
                Is.EqualTo(FixedPoint2.New(2)));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetOpenUi<PlantAnalyzerBUI>(CEntMan.GetEntity(analyzerNet),
                PlantAnalyzerUiKey.Key, out _), Is.True);
            Assert.That(TryFindWindow<PlantAnalyzerWindow>(out var window), Is.True);
            Assert.That(window!.FindControl<Label>("NoData").Visible, Is.False);
            var report = window.FindControl<BoxContainer>("ScanSummary").Children.OfType<PlantAnalyzerReportControl>().Single();
            Assert.That(report.FindControl<BoxContainer>("TrayStatus").Visible, Is.True);
            Assert.That(report.FindControl<BoxContainer>("PlantStatus").Visible, Is.False);
            Assert.That(report.FindControl<BoxContainer>("Reagents").ChildCount, Is.GreaterThan(0));
        });

        EntityUid plant = default;
        await Server.WaitAssertion(() =>
        {
            var trays = Server.System<PlantTraySystem>();
            trays.AdjustWater((tray, null), -25f);
            plant = SEntMan.SpawnAtPosition("WheatPlants", SEntMan.GetCoordinates(TargetCoords));
            trays.PlantingPlantInTray((tray, null), plant, healthOverride: 15f);
        });
        await Pair.RunTicksSync(75);
        await Server.WaitAssertion(() =>
        {
            var state = Report(analyzer);
            Assert.That(state.Plant, Is.Not.Null);
            Assert.That(state.Plant!.Health, Is.EqualTo(SComp<PlantHolderComponent>(plant).Health));
            // Water can be consumed between the one-second report samples.
            Assert.That(state.Tray!.Water, Is.InRange(SComp<PlantTrayComponent>(tray).WaterLevel, 75f));
            // Compare this plant's forecast with a real native harvest.
            Assert.That(state.Produce, Is.Not.Null);
            Assert.That(state.Produce!.Harvested, Is.False);
            var before = SEntMan.AllEntities<ProduceComponent>().Select(e => e.Owner).ToHashSet();
            Server.System<BotanySystem>().SpawnProduce((plant, null, null), SEntMan.GetCoordinates(TargetCoords), 1);
            var product = SEntMan.AllEntities<ProduceComponent>().Single(e => !before.Contains(e.Owner));
            var solutions = Server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(product.Owner, product.Comp.TargetSolution, out _, out var food), Is.True);
            var total = state.Produce.Reagents.Aggregate(FixedPoint2.Zero, (sum, reagent) => sum + reagent.Quantity);
            Assert.That(total, Is.EqualTo(food!.Volume));
            foreach (var reagent in state.Produce.Reagents)
                Assert.That(food.GetReagentQuantity(new(reagent.Reagent, null)), Is.EqualTo(reagent.Quantity));
        });
        await Interact();
        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<PlantAnalyzerWindow>(out var window), Is.True);
            var report = window!.FindControl<BoxContainer>("ScanSummary").Children.OfType<PlantAnalyzerReportControl>().Single();
            Assert.That(report.FindControl<BoxContainer>("PlantStatus").Visible, Is.True);
            Assert.That(window.FindControl<Collapsible>("ScanGenes").Visible, Is.True);
        });

        await Server.WaitAssertion(() =>
        {
            var scan = SComp<PlantAnalyzerComponent>(analyzer);
            Assert.That(scan.Plant, Is.EqualTo(plant));
            SEntMan.DeleteEntity(plant);
            Assert.That(scan.Plant, Is.Null);
            Assert.That(scan.Scanned, Is.EqualTo(tray));
        });
        await Pair.RunTicksSync(75);
        await Server.WaitAssertion(() => Assert.That(Report(analyzer).Plant, Is.Null));

        await Server.WaitPost(() => SUiSys.CloseUi(analyzer, PlantAnalyzerUiKey.Key));
        await Pair.RunTicksSync(5);
        await Activate(analyzerNet);
        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<PlantAnalyzerWindow>(out var window), Is.True);
            Assert.That(window!.FindControl<BoxContainer>("ScanSummary").ChildCount, Is.EqualTo(1));
        });

        await Server.WaitAssertion(() =>
        {
            SEntMan.DeleteEntity(tray);
            Assert.That(SComp<PlantAnalyzerComponent>(analyzer).Scanned, Is.Null);
        });
        await Pair.RunTicksSync(75);
        await Server.WaitAssertion(() => Assert.That(Report(analyzer).TargetName, Is.Null));
    }

    [Test]
    public async Task PreservedRandomHarvestMixtureIsReportedAsUnknownInsteadOfEmpty()
    {
        await SpawnTarget("SpaceshroomSeeds");
        var analyzerNet = await PlaceInHands("PlantAnalyzerDebug");
        await Interact();
        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            var produce = Report(SEntMan.GetEntity(analyzerNet)).Produce;
            Assert.That(produce, Is.Not.Null);
            Assert.That(produce!.Harvested, Is.False);
            Assert.That(produce.PreservesInitialMixture, Is.True);
            Assert.That(produce.Reagents, Is.Empty);
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<PlantAnalyzerWindow>(out var window), Is.True);
            var report = window!.FindControl<BoxContainer>("ScanSummary").Children.OfType<PlantAnalyzerReportControl>().Single();
            var message = report.FindControl<BoxContainer>("ProduceReagents").Children.OfType<Label>().Single();
            Assert.That(message.Text, Is.EqualTo(Loc.GetString("arcane-plant-analyzer-preserved-produce")));
        });
    }

    private PlantAnalyzerReportState Report(EntityUid analyzer)
    {
        Assert.That(SUiSys.TryGetUiState<PlantAnalyzerReportState>(analyzer, PlantAnalyzerUiKey.Key, out var state), Is.True);
        return state!;
    }

    private async Task SetMode(PlantAnalyzerModes mode)
    {
        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<PlantAnalyzerWindow>(out var window), Is.True);
            window!.FindControl<TabContainer>("Tabs").CurrentTab = (int) mode;
        });
        await Pair.RunTicksSync(10);
    }
}
