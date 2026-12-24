using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Server.Forensics;
using Content.Arcane.Shared.EvidenceHandling;
using Content.Arcane.Shared.Forensics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Examine;
using Content.Shared.Forensics;
using Content.Shared.Forensics.Components;
using Content.Shared.Item;
using Content.Shared.Inventory;
using Content.Shared.Labels.EntitySystems;
using Content.Shared.Lathe;
using Content.Shared.Paper;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Research.Prototypes;
using Content.Shared.Station.Systems;
using Content.Shared.Storage;
using Content.Shared.Stacks;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class EvidenceHandlingTest : InteractionTest
{
    private const string Bag = "ArcaneEvidenceBag";
    private const string Slot = ArcaneEvidenceBagComponent.EvidenceSlot;
    private const string TargetPrint = "training-item-print";
    private static readonly ProtoId<LatheRecipePrototype> EvidenceBagRecipe = Bag;
    private const string BagPrint = "training-bag-print";

    private static readonly ProtoId<LoadoutGroupPrototype> Trinkets = "Trinkets";
    private static readonly ProtoId<LoadoutPrototype> ExtraCamera = "ArcaneDetectiveTravelCamera";

    [Test]
    public async Task TravelCameraIsAnOptionalTrinketEquippedInTheBackpack()
    {
        await Server.WaitAssertion(() =>
        {
            const string roleId = "JobDetective";
            var role = ProtoMan.Index<RoleLoadoutPrototype>(roleId);
            var profile = HumanoidCharacterProfile.DefaultWithSpecies();
            var loadout = profile.GetLoadoutOrDefault(roleId, ServerSession, profile.Species, SEntMan, ProtoMan);
            Assert.That(loadout.SelectedLoadouts[Trinkets], Is.Empty);
            Assert.That(loadout.AddLoadout(Trinkets, ExtraCamera, ProtoMan), Is.True);
            loadout.EnsureValid(profile, ServerSession!, IoCManager.Instance!);
            Assert.That(loadout.SelectedLoadouts[Trinkets].Single().Prototype, Is.EqualTo(ExtraCamera));

            var humanoid = SEntMan.SpawnAtPosition("MobHuman", SEntMan.GetCoordinates(PlayerCoords));
            SEntMan.System<StationSpawningSystem>().EquipRoleLoadout(humanoid, loadout, role);
            Assert.That(SEntMan.System<InventorySystem>().TryGetSlotEntity(humanoid, "back", out var backpack), Is.True);
            var stored = SEntMan.GetComponent<StorageComponent>(backpack!.Value).Container.ContainedEntities;
            Assert.That(stored.Count(item => SEntMan.GetComponent<MetaDataComponent>(item).EntityPrototype?.ID == "TravelCamera"),
                Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RolesWithoutTrinketsCannotSelectTheCamera()
    {
        await Server.WaitAssertion(() =>
        {
            const string roleId = "JobBorg";
            var profile = HumanoidCharacterProfile.DefaultWithSpecies();
            var loadout = profile.GetLoadoutOrDefault(roleId, ServerSession, profile.Species, SEntMan, ProtoMan);
            loadout.SelectedLoadouts[Trinkets] = [new Loadout { Prototype = ExtraCamera }];
            loadout.EnsureValid(profile, ServerSession!, IoCManager.Instance!);
            Assert.That(loadout.SelectedLoadouts.ContainsKey(Trinkets), Is.False);
        });
    }

    [Test]
    public async Task DeletedOriginalLeavesASealedEmptyBagThatCanStillBeTornForItsLabel()
    {
        var bag = ToServer(await SpawnTarget(Bag));
        var slots = SEntMan.System<ItemSlotsSystem>();
        var label = EntityUid.Invalid;

        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var original = SEntMan.SpawnAtPosition("Wrench", coords);
            Assert.That(slots.TryInsert(bag, Slot, original, SPlayer), Is.True, "The original should seal the bag.");
            label = SEntMan.SpawnAtPosition("Paper", coords);
            SEntMan.System<PaperSystem>().SetContent(label, "Evidence A-7");
            Assert.That(slots.TryInsert(bag, LabelSystem.ContainerName, label, SPlayer), Is.True,
                "The written label belongs in the separate label slot.");

            SEntMan.DeleteEntity(original);
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.Null);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(bag).EntityName,
                Is.EqualTo(Loc.GetString("arcane-evidence-bag-name-missing")));
            var examine = SEntMan.System<ExamineSystemShared>().GetExamineText(bag, SPlayer);
            Assert.That(examine.ToString(), Does.Contain(Loc.GetString("arcane-evidence-bag-examine-missing")));
            Assert.That(examine.ToString(), Does.Contain("Evidence A-7"));

            var replacement = SEntMan.SpawnAtPosition("Wrench", coords);
            Assert.That(slots.TryInsert(bag, Slot, replacement, SPlayer), Is.False, "The seal cannot be reused.");
            Assert.That(HandSys.TryPickup(SPlayer, bag, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
        });

        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(InteractSys.UseInHandInteraction(SPlayer, bag), Is.True,
            "The sealed bag should start tearing even without the original."));
        await RunTicks(15);
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bag), Is.False);
            Assert.That(SEntMan.EntityExists(label), Is.True);
            Assert.That(SEntMan.System<SharedContainerSystem>().TryGetContainingContainer(label, out _), Is.False);
        });
    }

    [Test]
    public async Task OriginalScansThroughSealAndReturnsWithLabel()
    {
        var bag = ToServer(await SpawnTarget(Bag));
        var item = ToServer(await PlaceInHands("Wrench"));
        var slots = SEntMan.System<ItemSlotsSystem>();
        var paper = EntityUid.Invalid;

        await Server.WaitPost(() =>
        {
            SEntMan.EnsureComponent<ForensicsComponent>(item).Fingerprints.Add(TargetPrint);
            SEntMan.EnsureComponent<ForensicsComponent>(bag).Fibers.Add(BagPrint);
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
            Assert.That(slots.TryGetSlot(bag, Slot, out var slot), Is.True);
            Assert.That(slot!.Locked, Is.True);
            Assert.That(slots.TryEject(bag, Slot, SPlayer, out _), Is.False);
            Assert.That(SEntMan.System<SharedContainerSystem>().CanRemove(item, slot.ContainerSlot!), Is.False);
            Assert.That(SEntMan.GetComponent<ItemComponent>(bag).Size, Is.EqualTo(SEntMan.GetComponent<ItemComponent>(item).Size));
        });

        await Server.WaitPost(() =>
        {
            paper = SEntMan.SpawnAtPosition("Paper", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, paper, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
            SEntMan.System<PaperSystem>().SetContent(paper, "Evidence A-7");
        });
        await Pair.RunUntilSynced();
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<LabelSystem>().TryGetLabel<PaperComponent>(bag, out var label), Is.True);
            Assert.That(label!.Value.Owner, Is.EqualTo(paper));
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
        });

        var scannerNet = await PlaceInHands("ForensicScanner");
        var scanner = ToServer(scannerNet);
        await Interact();

        var surveyId = 0;
        await Server.WaitAssertion(() =>
        {
            var data = SEntMan.GetComponent<ForensicScannerComponent>(scanner);
            Assert.That(data.Fingerprints, Is.Empty);
            Assert.That(data.Fibers, Is.Empty);
            var entry = SEntMan.GetComponent<ArcaneForensicHistoryComponent>(scanner).Entries.Single();
            surveyId = entry.Summary.Id;
            Assert.That(entry.Summary.Analyzed, Is.False);
            Assert.That(entry.Summary.Present, Is.EqualTo(ForensicTraceTypes.Fingerprints));
            Assert.That(entry.Summary.Kind, Is.EqualTo(ForensicSourceKind.Package));
            Assert.That(entry.Summary.Subject, Is.EqualTo(SEntMan.GetComponent<MetaDataComponent>(item).EntityName));
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
        });
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var data = CEntMan.GetComponent<ForensicScannerComponent>(CEntMan.GetEntity(scannerNet));
            Assert.That(data.Fingerprints, Is.Empty);
            Assert.That(data.SolutionDNAs, Is.Empty);
        });
        await SendBui(ForensicScannerUiKey.Key, new ForensicScannerPrintMessage(), scannerNet);
        await SendBui(ForensicScannerUiKey.Key, new ForensicHistoryCommand(ForensicHistoryAction.Print, surveyId), scannerNet);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.EntityQuery<PaperComponent, MetaDataComponent>()
                .Any(e => e.Item2.EntityPrototype?.ID == "ForensicReportPaper"), Is.False));
        await CloseBui(ForensicScannerUiKey.Key, scannerNet);

        await Pickup(Target);
        await UseInHand();
        await RunTicks(15);
        await CancelDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bag), Is.True);
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
        });

        await UseInHand();
        await RunTicks(15);
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bag), Is.False);
            Assert.That(SEntMan.EntityQuery<AudioComponent>().Any(a => a.FileName == "/Audio/Items/Handcuffs/rope_breakout.ogg"),
                Is.True, "Tearing the bag must play its sound at the bag's coordinates rather than parenting it to the deleted bag.");
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(SEntMan.EntityExists(item), Is.True);
            Assert.That(SEntMan.EntityExists(paper), Is.True);
            Assert.That(containers.TryGetContainingContainer(item, out _), Is.False);
            Assert.That(containers.TryGetContainingContainer(paper, out _), Is.False);
            Assert.That(SEntMan.GetComponent<PaperComponent>(paper).Content, Is.EqualTo("Evidence A-7"));
        });
    }

    [Test]
    public async Task BagRejectsOversizeAndOtherContainersAndFitsLargeEvidenceInCabinet()
    {
        var bag = ToServer(await SpawnTarget(Bag));
        var item = ToServer(await PlaceInHands("Wrench"));
        var slots = SEntMan.System<ItemSlotsSystem>();
        var items = SEntMan.System<SharedItemSystem>();

        await Server.WaitPost(() => items.SetSize(item, "Huge"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.Null);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(item));
        });

        await Server.WaitPost(() => items.SetSize(item, "Large"));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
            Assert.That(SEntMan.GetComponent<ItemComponent>(bag).Size.Id, Is.EqualTo("Large"));
            var cabinet = SEntMan.SpawnAtPosition("filingCabinetDrawer", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SEntMan.System<SharedStorageSystem>().CanInsert(cabinet, bag, out _), Is.True);
        });

        var empty = ToServer(await SpawnTarget(Bag));
        var another = ToServer(await PlaceInHands(Bag));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(empty, Slot), Is.Null);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(another));
        });
    }

    [Test]
    public async Task DamageDestroysSealedBagAndEjectsEvidenceWithLabel()
    {
        var bag = ToServer(await SpawnTarget(Bag));
        var item = ToServer(await PlaceInHands("Wrench"));
        var slots = SEntMan.System<ItemSlotsSystem>();
        var paper = EntityUid.Invalid;

        await Interact();
        await Server.WaitPost(() =>
        {
            paper = SEntMan.SpawnAtPosition("Paper", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, paper, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
            SEntMan.System<PaperSystem>().SetContent(paper, "Evidence B-2");
        });
        await Pair.RunUntilSynced();
        await Interact();

        await Server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(bag, Slot), Is.EqualTo(item));
            Assert.That(SEntMan.System<LabelSystem>().TryGetLabel<PaperComponent>(bag, out var label), Is.True);
            Assert.That(label!.Value.Owner, Is.EqualTo(paper));

            var damage = new DamageSpecifier { DamageDict = new() { ["Blunt"] = 5 } };
            Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(bag, damage, out _), Is.True);
        });
        await RunTicks(5);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(bag), Is.False);
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(SEntMan.EntityExists(item), Is.True);
            Assert.That(SEntMan.EntityExists(paper), Is.True);
            Assert.That(containers.TryGetContainingContainer(item, out _), Is.False);
            Assert.That(containers.TryGetContainingContainer(paper, out _), Is.False);
            Assert.That(SEntMan.GetComponent<PaperComponent>(paper).Content, Is.EqualTo("Evidence B-2"));
        });
    }

    [Test]
    public async Task DetectiveKitRecorderAndRoundStartRecipeMatchTheirPrototypes()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var caseId = SEntMan.SpawnAtPosition("ArcaneBriefcaseDetective", coords);
            var storage = SEntMan.GetComponent<StorageComponent>(caseId);
            var contents = storage.Container.ContainedEntities.ToDictionary(i =>
                SEntMan.GetComponent<MetaDataComponent>(i).EntityPrototype!.ID);
            Assert.That(contents.Keys, Is.EquivalentTo(new[]
            {
                "ArcaneBoxEvidenceBag", "BoxEvidenceMarkers", "BoxForensicPad", "BloodTrak",
                "ForensicScanner", "HandLabeler", "TravelCamera", "HoloprojectorSecurity",
                "ArcaneForensicFieldKit", "ArcanePoliceTapeRoll",
            }));
            Assert.That(SEntMan.GetComponent<StackComponent>(contents["ArcanePoliceTapeRoll"]).Count, Is.EqualTo(6));
            Assert.That(SEntMan.GetComponent<StorageComponent>(contents["ArcaneBoxEvidenceBag"])
                .Container.ContainedEntities, Has.Count.EqualTo(5));
            var fieldTools = SEntMan.GetComponent<StorageComponent>(contents["ArcaneForensicFieldKit"])
                .Container.ContainedEntities.Select(i => SEntMan.GetComponent<MetaDataComponent>(i).EntityPrototype!.ID);
            Assert.That(fieldTools, Is.EquivalentTo(new[] { "ArcaneFingerprintLift", "ArcaneFingerprintLift",
                "ArcaneFiberCollector", "ArcaneFiberCollector", "ArcaneBloodSwab", "ArcaneBloodSwab" }));


            var recorderBox = SEntMan.SpawnAtPosition("BoxTapeRecorder", coords);
            var tapes = SEntMan.GetComponent<StorageComponent>(recorderBox).Container.ContainedEntities
                .Select(i => SEntMan.GetComponent<MetaDataComponent>(i).EntityPrototype!.ID).ToArray();
            Assert.That(tapes, Is.EquivalentTo(new[] { "TapeRecorder", "CassetteTape", "CassetteTape", "CassetteTape", "CassetteTape" }));

            var containers = SEntMan.System<SharedContainerSystem>();
            foreach (var (source, supplied) in new[]
                     {
                         ("LockerDetectiveFilled", "ArcaneBriefcaseDetective"),
                         ("CrateSecuritySupplies", "ArcaneBoxEvidenceBag"),
                     })
            {
                var spawned = SEntMan.SpawnAtPosition(source, coords);
                Assert.That(containers.TryGetContainer(spawned, "entity_storage", out var inventory), Is.True);
                Assert.That(inventory!.ContainedEntities.Select(i =>
                    SEntMan.GetComponent<MetaDataComponent>(i).EntityPrototype!.ID), Does.Contain(supplied));
            }

            var techFab = SEntMan.SpawnAtPosition("SecurityTechFab", coords);
            var fab = SEntMan.GetComponent<LatheComponent>(techFab);
            var recipes = SEntMan.System<SharedLatheSystem>();
            var staticRecipes = new HashSet<ProtoId<LatheRecipePrototype>>();
            var dynamicRecipes = new HashSet<ProtoId<LatheRecipePrototype>>();
            recipes.AddRecipesFromPacks(staticRecipes, fab.StaticPacks);
            recipes.AddRecipesFromPacks(dynamicRecipes, fab.DynamicPacks);
            Assert.That(staticRecipes, Does.Contain(EvidenceBagRecipe), "Available before researching any technology.");
            Assert.That(dynamicRecipes, Does.Not.Contain(EvidenceBagRecipe), "Not gated behind research.");
        });
    }
}
