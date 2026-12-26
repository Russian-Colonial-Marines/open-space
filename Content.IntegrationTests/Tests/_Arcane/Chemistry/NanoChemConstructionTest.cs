using System.Numerics;
using Content.Arcane.Client.Chemistry;
using Content.Arcane.Server.Chemistry;
using Content.Arcane.Shared.Chemistry;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Power.EntitySystems;
using Content.Shared.UserInterface;
using Robust.Client.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane.Chemistry;

public sealed class NanoChemConstructionTest : InteractionTest
{
    private const string Terminal = "NanoChemWallTerminal";
    private const string Frame = "NanoChemWallFrame";
    private const string Board = "NanoChemCircuitboard";

    private async Task BuildWallFrame()
    {
        TargetCoords = SEntMan.GetNetCoordinates(SEntMan.GetCoordinates(PlayerCoords).Offset(Vector2.UnitY));
        await SetTile(Plating, grid: MapData.Grid);
        await Spawn("WallSolid");
        await StartConstruction(Terminal);
        await InteractUsing(Steel, 3);
        await RunTicks(8);
        Assert.That(Target?.IsClientSide(), Is.False, "The server did not create the wall frame.");
        AssertPrototype(Frame);
    }

    [Test]
    public async Task StaleFreeSnapshotDoesNotOpenAnOccupiedTerminal()
    {
        await BuildWallFrame();
        await InteractUsing(Board);
        var target = Target!.Value;
        var terminal = SEntMan.GetEntity(target);
        var otherPlayer = await Spawn("InteractionTestMob", PlayerCoords);
        var otherOperator = SEntMan.GetEntity(otherPlayer);
        var serverUi = SEntMan.System<SharedUserInterfaceSystem>();
        await Server.WaitPost(() => SEntMan.System<SharedPowerReceiverSystem>().SetNeedsPower(terminal, false));
        await RunTicks(15);

        await Server.WaitAssertion(() =>
        {
            serverUi.OpenUi(terminal, NanoChemUiKey.Key, otherOperator);
            Assert.That(serverUi.IsUiOpen(terminal, NanoChemUiKey.Key, otherOperator), Is.True);
        });

        await Client.WaitAssertion(() =>
        {
            var clientTerminal = CEntMan.GetEntity(target);
            var activation = CEntMan.GetComponent<ActivatableUIComponent>(clientTerminal);
            var clientUi = CEntMan.System<SharedUserInterfaceSystem>();
            Assert.That(activation.CurrentSingleUser, Is.Null, "The client must still see the previous free snapshot.");
            Assert.That(CEntMan.System<ActivatableUISystem>().InteractUI(CPlayer, clientTerminal, activation), Is.False);
            Assert.That(clientUi.TryGetOpenUi(clientTerminal, NanoChemUiKey.Key, out _), Is.False);
            clientUi.OpenUi(clientTerminal, NanoChemUiKey.Key, CPlayer);
            Assert.That(clientUi.TryGetOpenUi(clientTerminal, NanoChemUiKey.Key, out _), Is.False);

            // Occupancy can also be known while the other player's BUI actor is private.
            var activatable = CEntMan.System<ActivatableUISystem>();
            activatable.SetCurrentSingleUser(clientTerminal, ToClient(otherPlayer), activation);
            Assert.That(clientUi.IsUiOpen(clientTerminal, NanoChemUiKey.Key), Is.False);
            Assert.That(activatable.InteractUI(CPlayer, clientTerminal, activation), Is.False);
            Assert.That(clientUi.TryGetOpenUi(clientTerminal, NanoChemUiKey.Key, out _), Is.False);
            activatable.SetCurrentSingleUser(clientTerminal, null, activation);
        });

        await Server.WaitAssertion(() =>
        {
            var activation = SEntMan.GetComponent<ActivatableUIComponent>(terminal);
            SEntMan.System<ActivatableUISystem>().InteractUI(SPlayer, terminal, activation);
            Assert.That(serverUi.IsUiOpen(terminal, NanoChemUiKey.Key, SPlayer), Is.False);
            Assert.That(activation.CurrentSingleUser, Is.EqualTo(otherOperator), "A rejected open must preserve the current operator.");
            Assert.That(serverUi.IsUiOpen(terminal, NanoChemUiKey.Key, otherOperator), Is.True);
            serverUi.CloseUi(terminal, NanoChemUiKey.Key, otherOperator);
        });

        await Activate();
        await Client.WaitAssertion(() =>
        {
            var clientUi = CEntMan.System<SharedUserInterfaceSystem>();
            Assert.That(clientUi.TryGetOpenUi<NanoChemBoundUserInterface>(CEntMan.GetEntity(target), NanoChemUiKey.Key,
                out var bui), Is.True);
            Assert.That(bui!.IsOpened, Is.True, "Server approval must still open the real client window.");
            Assert.That(bui.WorkspaceReady, Is.True, "The opened editor must receive its directed workspace snapshot.");
        });
    }

    [Test]
    public async Task OnlyChemistryCanConfigureTerminal()
    {
        await BuildWallFrame();
        await InteractUsing(Board);
        var terminal = SEntMan.GetEntity(Target!.Value);
        var power = SEntMan.System<SharedPowerReceiverSystem>();
        var ui = SEntMan.System<SharedUserInterfaceSystem>();
        await Server.WaitPost(() => power.SetNeedsPower(terminal, false));
        await RunTicks(15);
        await Activate();

        var preset = NanoChemSettings.Standard with
        {
            Surplus = 45,
            ToleranceUnit = NanoChemToleranceUnit.Units,
            SecondVessel = true,
        };
        uint session = 0;
        await Server.WaitAssertion(() =>
        {
            Assert.That(ui.TryGetUiState<NanoChemUiSession>(terminal, NanoChemUiKey.Key, out var state), Is.True);
            session = state!.Session;
            Assert.That(ui.IsUiOpen(terminal, NanoChemUiKey.Key, SPlayer), Is.True);
        });

        await SendBui(NanoChemUiKey.Key, new NanoChemSaveSettingsMessage(session, preset));
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<NanoChemServerComponent>(terminal).Settings, Is.EqualTo(NanoChemSettings.Standard)));

        await Server.WaitPost(() =>
        {
            var access = SEntMan.EnsureComponent<AccessComponent>(SPlayer);
            SEntMan.System<SharedAccessSystem>().TrySetTags(SPlayer, ["Chemistry"], access);
        });
        await RunTicks(20);
        await SendBui(NanoChemUiKey.Key, new NanoChemSaveSettingsMessage(session, preset));
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<NanoChemServerComponent>(terminal).Settings, Is.EqualTo(preset)));
    }
}
