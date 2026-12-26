#nullable enable
using System.Linq;
using Content.IntegrationTests.Tests._Arcane;
using Content.IntegrationTests.Tests.Interaction;
using Content.OpenSpace.Client.Radio;
using Content.OpenSpace.Server.Radio;
using Content.OpenSpace.Shared.Radio;
using Content.Shared.Charges.Systems;
using Content.Shared.Emag.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Radio.Components;
using Content.Shared.Radio.EntitySystems;
using Content.Shared.Speech;
using Moq;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class HandheldRadioFrequencyTest : InteractionTest
{
    private const HandheldRadioUiKey Key = HandheldRadioUiKey.Key;
    private const string Common = "RadioHandheld";
    private const string Security = "RadioHandheldSecurity";
    private const string Syndicate = "RadioHandheldSyndicate";

    protected override string PlayerPrototype => "MobHuman";

    private async Task Select(NetEntity radio)
    {
        if (!SUiSys.IsUiOpen(ToServer(radio), Key, SPlayer))
        {
            await Activate(radio);
            await Pair.RunUntilSynced();
        }

        Assert.That(TryGetBui(Key, out var bui, radio), Is.True);
        Assert.That(bui, Is.TypeOf<HandheldFrequencyRadioBoundUserInterface>());
    }

    private async Task<NetEntity> OpenRadio(string prototype)
    {
        var radio = await Spawn(prototype, PlayerCoords);
        await Select(radio);
        return radio;
    }

    private HandheldRadioUiState State(NetEntity radio)
        => SEntMan.System<HandheldRadioSystem>().GetState(ToServer(radio));

    private async Task Power(NetEntity radio, bool powered)
    {
        await Select(radio);
        await SendBui(Key, new HandheldRadioSetPowerMessage(powered), radio);
        // These domain tests drive the BUI directly, not the window that owns request IDs.
        // Explicitly request a fresh snapshot after the mutation.
        await RunTicks(15);
        await SendBui(Key, new HandheldRadioRequestStateMessage(), radio);
    }

    private async Task Tune(NetEntity radio, int frequency)
    {
        await Select(radio);
        await SendBui(Key, new HandheldRadioTuneMessage(frequency), radio);
        await RunTicks(15);
        await SendBui(Key, new HandheldRadioRequestStateMessage(), radio);
    }

    private static void Rows(HandheldRadioUiState state, params (int Frequency, int Count, bool Reserved)[] expected)
        => Assert.That(state.Frequencies.Select(row => (row.Frequency, row.Count, row.Reserved)),
            Is.EqualTo(expected.OrderBy(entry => entry.Frequency)));

    private static HandheldRadioFrequencyRange[] AllowedFor(string prototype, bool emagged)
    {
        var ranges = new List<HandheldRadioFrequencyRange> { new(140, 159) };
        if (emagged || prototype == Security)
            ranges.Add(new HandheldRadioFrequencyRange(220, 229));
        if (emagged || prototype == Syndicate)
            ranges.Add(new HandheldRadioFrequencyRange(440, 449));
        return ranges.ToArray();
    }

    private static void AssertAllowed(HandheldRadioUiState state, string prototype, bool emagged)
        => Assert.That(state.AllowedRanges, Is.EqualTo(AllowedFor(prototype, emagged)));

    private static void AssertRangeHint(HandheldFrequencyRadioWindow window, string prototype, bool emagged)
    {
        var ranges = AllowedFor(prototype, emagged);
        var formatted = string.Join(", ", ranges.Select(range => $"{range.Start}\u2013{range.End}"));
        var input = window.FindControl<LineEdit>("FrequencyInput");
        Assert.That(input.ToolTip, Is.EqualTo(Loc.GetString("os-handheld-radio-range", ("ranges", formatted))));
    }

    [Test]
    public async Task TuningAndOccupancyAreFilteredForEachDevice()
    {
        var ordinary = await OpenRadio(Common);
        var guard = await OpenRadio(Security);
        var syndie = await OpenRadio(Syndicate);
        await Power(ordinary, true);
        await Power(guard, true);
        await Power(syndie, true);
        var common = 0;
        var security = 0;
        var syndicate = 0;
        await Server.WaitAssertion(() =>
        {
            common = State(ordinary).Frequency;
            security = State(guard).Frequency;
            syndicate = State(syndie).Frequency;
            Assert.That(new[] { common, security, syndicate }.Distinct().Count(), Is.EqualTo(3));
            AssertAllowed(State(ordinary), Common, false);
            AssertAllowed(State(guard), Security, false);
            AssertAllowed(State(syndie), Syndicate, false);
            Rows(State(ordinary), (common, 1, false));
            Rows(State(guard), (common, 1, false), (security, 1, true));
            Rows(State(syndie), (common, 1, false), (syndicate, 1, true));
        });

        await Tune(ordinary, security);
        await Tune(ordinary, syndicate);
        await Tune(ordinary, int.MinValue);
        await Tune(guard, syndicate);
        await Tune(syndie, security);
        await Server.WaitAssertion(() =>
        {
            Assert.That(State(ordinary).Frequency, Is.EqualTo(common));
            Assert.That(State(guard).Frequency, Is.EqualTo(security));
            Assert.That(State(syndie).Frequency, Is.EqualTo(syndicate));
        });

        await Tune(guard, common);
        await Tune(syndie, common);
        await Tune(syndie, common);
        await Power(syndie, true);
        await Server.WaitAssertion(() => Rows(State(ordinary), (common, 3, false)));

        await Power(guard, false);
        await Power(guard, false);
        await Server.WaitAssertion(() =>
        {
            Rows(State(ordinary), (common, 2, false));
            Assert.That(State(guard).Powered, Is.False);
            Assert.That(State(guard).Frequency, Is.EqualTo(common));
            Rows(State(guard));
        });
        await Power(guard, true);
        await Tune(guard, security);
        await Delete(syndie);
        await Server.WaitAssertion(() =>
        {
            Rows(State(ordinary), (common, 1, false));
            Rows(State(guard), (common, 1, false), (security, 1, true));
        });
    }

    [TestCase(Common)]
    [TestCase(Security)]
    [TestCase(Syndicate)]
    public async Task EmagIsScopedToOneItemAndSpendsOneCharge(string prototype)
    {
        var target = await OpenRadio(prototype);
        var other = await OpenRadio(prototype);
        var guard = await OpenRadio(Security);
        var syndie = await OpenRadio(Syndicate);
        var emag = await Spawn("Emag", PlayerCoords);
        await Power(target, false);
        await Power(other, true);
        await Power(guard, true);
        await Power(syndie, true);

        // Only the intended target window is displayed when checking its initial LCD state.
        await CloseBui(Key, guard);
        await CloseBui(Key, syndie);
        await CloseBui(Key, other);
        await Pair.RunUntilSynced();
        var targetWindow = GetWindow<HandheldFrequencyRadioWindow>();
        var indicator = targetWindow.FindControl<Label>("EmagIndicator");
        var shell = targetWindow.FindControl<TextureRect>("DeviceShell");
        var emaggedShell = prototype == Security
            ? "/Textures/_OpenSpace/Interface/Radio/handheld-shell-security-emagged.png"
            : "/Textures/_OpenSpace/Interface/Radio/handheld-shell-emagged.png";
        var normalShell = prototype == Security
            ? "/Textures/_OpenSpace/Interface/Radio/handheld-shell-security.png"
            : "/Textures/_OpenSpace/Interface/Radio/handheld-shell.png";
        HandheldRadioSnapshotProbeComponent targetProbe = default!;
        HandheldRadioSnapshotProbeComponent otherProbe = default!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(indicator.Visible, Is.False);
            AssertRangeHint(targetWindow, prototype, false);
            Assert.That(shell.Texture, Is.SameAs(Client.ResolveDependency<IResourceCache>().GetResource<TextureResource>(normalShell).Texture));
            targetProbe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(target));
            otherProbe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(other));
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(target), Key, out _), Is.False);
        });

        // Request the actual off-state snapshot to prove that allowed ranges are private
        // device permissions, rather than a list derived from powered occupants.
        await RunTicks(30);
        await SendBui(Key, new HandheldRadioRequestStateMessage(), target);
        await Client.WaitAssertion(() =>
        {
            Assert.That(targetProbe.Snapshots, Is.Not.Empty);
            Assert.That(targetProbe.Snapshots[^1].Powered, Is.False);
            AssertAllowed(targetProbe.Snapshots[^1], prototype, false);
        });

        // Keep another clean radio subscribed while the target is cracked. Its private
        // snapshot must continue to be clean; the target's marker is not a shared flag.
        await Select(other);
        await RunTicks(60);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(otherProbe.Snapshots, Is.Not.Empty);
            Assert.That(otherProbe.Snapshots[^1].Emagged, Is.False);
            AssertAllowed(otherProbe.Snapshots[^1], prototype, false);
            targetProbe.Snapshots.Clear();
            otherProbe.Snapshots.Clear();
        });

        var defaultFrequency = 0;
        var secure = 0;
        var clandestine = 0;
        await Server.WaitAssertion(() =>
        {
            var tool = ToServer(emag);
            var uid = ToServer(target);
            secure = State(guard).Frequency;
            clandestine = State(syndie).Frequency;
            defaultFrequency = State(target).Frequency;
            Assert.That(State(target).Emagged, Is.False);
            AssertAllowed(State(target), prototype, false);
            AssertAllowed(State(other), prototype, false);
            Assert.That(State(other).Emagged, Is.False);
            var charges = SEntMan.System<SharedChargesSystem>();
            var hack = SEntMan.System<EmagSystem>();
            var before = charges.GetCurrentCharges(tool);
            Assert.That(before, Is.Positive);
            Assert.That(hack.TryEmagEffect(tool, SPlayer, uid), Is.True);
            Assert.That(charges.GetCurrentCharges(tool), Is.EqualTo(before - 1));
            Assert.That(hack.TryEmagEffect(tool, SPlayer, uid), Is.False);
            Assert.That(charges.GetCurrentCharges(tool), Is.EqualTo(before - 1));
            Assert.That(State(target).Frequency, Is.EqualTo(defaultFrequency));
            Assert.That(State(target).Powered, Is.False);
            Assert.That(State(target).Emagged, Is.True);
            AssertAllowed(State(target), prototype, true);
            AssertAllowed(State(other), prototype, false);
            Assert.That(State(other).Emagged, Is.False);
        });

        // The successful hack changes the flag while power and tuning are unchanged.
        // It must deliver a real targeted update rather than merely changing server state.
        await RunTicks(30);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(targetProbe.Snapshots, Is.Not.Empty);
            Assert.That(targetProbe.Snapshots[^1].Emagged, Is.True);
            AssertAllowed(targetProbe.Snapshots[^1], prototype, true);
            Assert.That(targetProbe.Snapshots[^1].Powered, Is.False);
            Assert.That(targetProbe.Snapshots[^1].Frequency, Is.EqualTo(defaultFrequency));
            Assert.That(otherProbe.Snapshots.All(snapshot => !snapshot.Emagged), Is.True);
            Assert.That(indicator.Visible, Is.True);
            AssertRangeHint(targetWindow, prototype, true);
            Assert.That(indicator.Text, Is.Not.Empty);
            Assert.That(shell.Texture, Is.SameAs(Client.ResolveDependency<IResourceCache>().GetResource<TextureResource>(emaggedShell).Texture));
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(target), Key, out _), Is.False);
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(other), Key, out _), Is.False);
        });

        await CloseBui(Key, other);
        await Pair.RunUntilSynced();
        await Power(target, true);
        await Tune(target, secure);
        await Server.WaitAssertion(() => Assert.That(State(target).Frequency, Is.EqualTo(secure)));
        await Tune(target, clandestine);
        await Power(target, false);
        await Power(target, true);
        await Client.WaitAssertion(() =>
        {
            Assert.That(indicator.Visible, Is.True);
            AssertRangeHint(targetWindow, prototype, true);
            Assert.That(shell.Texture, Is.SameAs(Client.ResolveDependency<IResourceCache>().GetResource<TextureResource>(emaggedShell).Texture));
        });
        await CloseBui(Key, target);
        await Select(other);
        await RunTicks(30);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var cleanWindow = GetWindow<HandheldFrequencyRadioWindow>();
            var cleanIndicator = cleanWindow.FindControl<Label>("EmagIndicator");
            Assert.That(cleanIndicator.Visible, Is.False);
            AssertRangeHint(cleanWindow, prototype, false);
            var cleanShell = cleanWindow.FindControl<TextureRect>("DeviceShell");
            Assert.That(cleanShell.Texture, Is.SameAs(Client.ResolveDependency<IResourceCache>().GetResource<TextureResource>(normalShell).Texture));
            Assert.That(otherProbe.Snapshots, Is.Not.Empty);
            Assert.That(otherProbe.Snapshots[^1].Emagged, Is.False);
            AssertAllowed(otherProbe.Snapshots[^1], prototype, false);
        });
        await Server.WaitAssertion(() =>
        {
            Assert.That(State(target).Frequency, Is.EqualTo(clandestine));
            Assert.That(State(target).Emagged, Is.True);
            AssertAllowed(State(target), prototype, true);
            AssertAllowed(State(other), prototype, false);
            Assert.That(State(other).Emagged, Is.False);
            Assert.That(State(target).Frequencies.Any(row => row.Frequency == secure && row.Reserved), Is.True);
            Assert.That(State(target).Frequencies.Any(row => row.Frequency == clandestine && row.Reserved), Is.True);
            var recipient = SEntMan.SpawnAtPosition("MobHuman", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(recipient, ToServer(target),
                checkActionBlocker: false), Is.True);
            Assert.That(State(target).Frequency, Is.EqualTo(clandestine));
            Assert.That(State(target).Emagged, Is.True);
            AssertAllowed(State(target), prototype, true);
            AssertAllowed(State(other), prototype, false);
            Assert.That(State(other).Emagged, Is.False);
            Assert.That(State(other).Frequencies.Any(row => row.Frequency == secure), Is.EqualTo(prototype == Security));
            Assert.That(State(other).Frequencies.Any(row => row.Frequency == clandestine), Is.EqualTo(prototype == Syndicate));
        });
    }

    [Test]
    public async Task UninitializedMapPreservesSavedFrequenciesUntilMapInitialization()
    {
        MapId map = default;
        var defaults = new Dictionary<EntityUid, int>();
        var custom = EntityUid.Invalid;

        try
        {
            await Server.WaitAssertion(() =>
            {
                var mapUid = MapSystem.CreateMap(out map, runMapInit: false);
                var coords = new EntityCoordinates(mapUid, Vector2.Zero);
                Assert.That(MapSystem.IsInitialized(map), Is.False);
                foreach (var (prototype, frequency) in new[] { (Common, 145), (Security, 225), (Syndicate, 445) })
                {
                    var uid = SEntMan.SpawnEntity(prototype, coords);
                    defaults.Add(uid, frequency);
                    Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(uid).Frequency, Is.Zero,
                        $"{prototype} must retain its serialized prototype value before MapInit.");
                }

                // Simulate a map-saved component override, applied before component startup.
                var overrides = new ComponentRegistry
                {
                    ["HandheldRadioTuning"] = new EntityPrototype.ComponentRegistryEntry(
                        new HandheldRadioTuningComponent
                        {
                            Profile = HandheldRadioProfile.Security,
                            Frequency = 226
                        })
                };
                custom = SEntMan.SpawnEntity(Security, coords, overrides);
                Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(custom).Frequency, Is.EqualTo(226));
            });

            // Device synchronization runs during normal ticks even while the map is uninitialized.
            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                Assert.That(MapSystem.IsInitialized(map), Is.False);
                foreach (var uid in defaults.Keys)
                    Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(uid).Frequency, Is.Zero);
                Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(custom).Frequency, Is.EqualTo(226));
                MapSystem.InitializeMap(map);
            });

            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                Assert.That(MapSystem.IsInitialized(map), Is.True);
                var radio = SEntMan.System<HandheldRadioSystem>();
                foreach (var (uid, expected) in defaults)
                {
                    Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(uid).Frequency,
                        Is.EqualTo(expected), "MapInit must materialize the runtime frequency.");
                    Assert.That(radio.GetState(uid).Frequency, Is.EqualTo(expected));
                }
                Assert.That(radio.GetState(custom).Frequency, Is.EqualTo(226));
                Assert.That(SEntMan.GetComponent<HandheldRadioTuningComponent>(custom).Frequency, Is.EqualTo(226));
            });
        }
        finally
        {
            if (map != MapId.Nullspace)
                await Server.WaitPost(() => MapSystem.DeleteMap(map));
        }
    }

    [Test]
    public async Task SecurityOccupancyFollowsRadioWhenItsContainerMovesBetweenMaps()
    {
        var observer = await OpenRadio(Security);
        var radio = await OpenRadio(Security);
        await Power(observer, true);
        await Power(radio, true);
        var frequency = 0;
        MapId remote = default;
        EntityUid remoteMap = default;
        EntityUid carrier = default;
        await Server.WaitAssertion(() =>
        {
            frequency = State(observer).Frequency;
            Rows(State(observer), (frequency, 2, true));
            remoteMap = MapSystem.CreateMap(out remote);
            carrier = SEntMan.SpawnAtPosition("MobHuman", ToServer(PlayerCoords));
            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(carrier, ToServer(radio),
                checkActionBlocker: false), Is.True);
        });
        try
        {
            await Server.WaitPost(() => Transform.SetCoordinates(carrier, new EntityCoordinates(remoteMap, Vector2.Zero)));
            await RunTicks(30);
            await Server.WaitAssertion(() => Rows(State(observer), (frequency, 1, true)));
            await Server.WaitPost(() => Transform.SetCoordinates(carrier, ToServer(PlayerCoords)));
            await RunTicks(30);
            await Server.WaitAssertion(() => Rows(State(observer), (frequency, 2, true)));
        }
        finally
        {
            await Server.WaitPost(() => MapSystem.DeleteMap(remote));
        }
    }

    [Test]
    public async Task OnlyAuthorizedReceiversHearThePhysicalRadio()
    {
        var source = await OpenRadio(Security);
        var listener = await OpenRadio(Security);
        var ordinary = await OpenRadio(Common);
        var syndie = await OpenRadio(Syndicate);
        await Power(source, true);
        await Power(listener, true);
        await Power(ordinary, true);
        await Power(syndie, true);
        var tool = await Spawn("Emag", PlayerCoords);
        var secure = 0;
        var common = 0;
        await Server.WaitAssertion(() =>
        {
            secure = State(source).Frequency;
            common = State(ordinary).Frequency;
            foreach (var target in new[] { listener, ordinary, syndie })
                SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(target)).ExpectedSource = ToServer(source);
        });

        async Task Speak(string phrase, int permitted, int nt, int hostile)
        {
            await Server.WaitAssertion(() =>
            {
                SEntMan.EventBus.RaiseLocalEvent(ToServer(source), new ListenEvent(phrase, SPlayer, "TauCetiBasic"));
                Assert.That(Comp<P09RadioProbeComponent>(listener).Messages.Count, Is.EqualTo(permitted));
                Assert.That(Comp<P09RadioProbeComponent>(ordinary).Messages.Count, Is.EqualTo(nt));
                Assert.That(Comp<P09RadioProbeComponent>(syndie).Messages.Count, Is.EqualTo(hostile));
            });
            await RunTicks(2);
        }

        await Speak("Alpha", 1, 0, 0);
        await Server.WaitAssertion(() => Assert.That(
            SEntMan.System<EmagSystem>().TryEmagEffect(ToServer(tool), SPlayer, ToServer(ordinary)), Is.True));
        await Tune(ordinary, secure);
        await Speak("Bravo", 2, 1, 0);
        await Server.WaitAssertion(() =>
        {
            var probe = Comp<P09RadioProbeComponent>(listener);
            probe.ExpectedSource = ToServer(ordinary);
            SEntMan.EventBus.RaiseLocalEvent(ToServer(ordinary), new ListenEvent("Authorized reply", SPlayer, "TauCetiBasic"));
            Assert.That(probe.Messages, Has.Count.EqualTo(3), "The individual altered radio can also transmit.");
            probe.ExpectedSource = ToServer(source);
        });
        await Power(listener, false);
        await Speak("Charlie", 3, 2, 0);
        await Power(source, false);
        await Speak("Delta", 3, 2, 0);
        await Power(source, true);
        await Tune(source, common);
        await Tune(syndie, common);
        await Speak("Echo", 3, 2, 1);
    }

    private static readonly TimeSpan MutationCooldown = TimeSpan.FromMilliseconds(250);

    private sealed class ControlledUiClock(Func<Task> restore) : IAsyncDisposable
    {
        public TimeSpan Now;

        public ValueTask DisposeAsync() => new(restore());
    }

    private async Task<ControlledUiClock> ControlWindowRealTime(HandheldFrequencyRadioWindow window)
    {
        var clock = new ControlledUiClock(() => Client.WaitPost(() =>
        {
            // No global clock is changed; restore only the live window's dependencies.
            if (!window.Disposed)
                Client.InstanceDependencyCollection.InjectDependencies(window, oneOff: true);
        }));
        await Client.WaitPost(() =>
        {
            var gameTiming = Client.ResolveDependency<IGameTiming>();
            clock.Now = gameTiming.RealTime;
            var controlled = new Mock<IGameTiming>();
            controlled.SetupGet(timing => timing.RealTime).Returns(() => clock.Now);
            controlled.SetupGet(timing => timing.CurTime).Returns(() => gameTiming.CurTime);
            controlled.SetupGet(timing => timing.TickPeriod).Returns(() => gameTiming.TickPeriod);

            // Use an independent dependency collection, following the vote timing tests.
            // Only the radio window sees the deterministic RealTime; the client loop and
            // network continue to use their real engine timing.
            var dependencies = IDependencyCollection.CreateFrom(Client.InstanceDependencyCollection);
            dependencies.RegisterInstance<IGameTiming>(controlled.Object);
            dependencies.BuildGraph();
            dependencies.InjectDependencies(window, oneOff: true);
            Assert.That(dependencies.Resolve<IGameTiming>(), Is.SameAs(controlled.Object));
            Assert.That(Client.ResolveDependency<IGameTiming>(), Is.SameAs(gameTiming));
        });
        return clock;
    }

    private async Task AdvanceMutationCooldown(ControlledUiClock clock, Button power)
    {
        var serverBefore = TimeSpan.Zero;
        await Server.WaitAssertion(() => serverBefore = Server.Timing.CurTime);
        await Client.WaitAssertion(() => Assert.That(power.Disabled, Is.True));

        // The server gate is simulation-time based. Advance enough real simulation ticks
        // to cross its cooldown while the window's injected real-time clock stays frozen.
        var ticks = (int) Math.Ceiling(MutationCooldown.TotalSeconds / Server.Timing.TickPeriod.TotalSeconds) + 1;
        await RunTicks(ticks);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(Server.Timing.CurTime - serverBefore,
            Is.GreaterThanOrEqualTo(MutationCooldown)));
        await Client.WaitAssertion(() => Assert.That(power.Disabled, Is.True,
            "Server simulation time alone must not release the client cooldown."));

        await Client.WaitPost(() => clock.Now += MutationCooldown - TimeSpan.FromMilliseconds(1));
        await RunTicks(2);
        await Client.WaitAssertion(() => Assert.That(power.Disabled, Is.True,
            "The client remains locked before the real-time cooldown boundary."));
        await Client.WaitPost(() => clock.Now += TimeSpan.FromMilliseconds(1));
        await RunTicks(2);
        await Client.WaitAssertion(() => Assert.That(power.Disabled, Is.False,
            "The client unlocks at the deterministic cooldown boundary."));
    }

    [Test]
    public async Task PrivateWindowTracksOnlyVisibleRowsAndAppliesAnExplicitDraft()
    {
        var ordinary = await OpenRadio(Common);
        var guard = await OpenRadio(Security);
        await Power(guard, true);
        var restricted = 0;
        var common = 0;
        await Server.WaitAssertion(() =>
        {
            restricted = State(guard).Frequency;
            common = State(ordinary).Frequency;
        });
        await Power(ordinary, true);
        await Pair.RunUntilSynced();
        await CloseBui(Key, guard);
        await Pair.RunUntilSynced();
        var window = GetWindow<HandheldFrequencyRadioWindow>();
        var draft = window.FindControl<LineEdit>("FrequencyInput");
        var apply = window.FindControl<Button>("ApplyButton");
        var power = window.FindControl<Button>("PowerButton");
        await using var clock = await ControlWindowRealTime(window);
        var current = window.FindControl<Label>("CurrentFrequency");
        var list = window.FindControl<BoxContainer>("FrequencyList");
        var feedback = window.FindControl<RichTextLabel>("Feedback");

        await Client.WaitAssertion(() =>
        {
            Assert.That(current.Text, Is.EqualTo(common.ToString()));
            Assert.That(current.FontOverride, Is.Not.Null);
            Assert.That(current.PixelSize.Y, Is.GreaterThanOrEqualTo(current.FontOverride!.GetHeight(current.UIScale)));
            Assert.That(list.ChildCount, Is.EqualTo(1));
            var row = (ContainerButton)list.GetChild(0);
            var rowContent = (BoxContainer)row.GetChild(0);
            var labels = rowContent.Children.OfType<Label>().ToDictionary(label => label.Name!);
            Assert.That(labels["FrequencyText"].Text, Is.EqualTo(common.ToString()));
            Assert.That(labels["FrequencyCount"].Text, Is.EqualTo("(1)"));
            Assert.That(labels["FrequencyReservation"].Visible, Is.False);
            // The freestanding security radio is in PVS, not held or open for this user.
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(guard), Key, out _), Is.False);
            // Even the actively held ordinary radio must not publish the private snapshot as generic state.
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(ordinary), Key, out _), Is.False);
            draft.SetText("oops", true);
            Assert.That(apply.Disabled, Is.True);
            Assert.That(feedback.Visible, Is.True);
            AssertRangeHint(window, Common, false);
            var invalid = feedback.Visible;
            draft.SetText(restricted.ToString(), true);
            Assert.That(apply.Disabled, Is.True, "A known restricted number is outside this device's disclosed plan.");
            Assert.That(feedback.Visible, Is.EqualTo(invalid));
            draft.SetText("200", true);
            Assert.That(apply.Disabled, Is.True, "An unassigned number is rejected locally in the same way.");
            Assert.That(feedback.Visible, Is.EqualTo(invalid));
            Assert.That(current.Text, Is.EqualTo(common.ToString()));
            draft.SetText((common + 1).ToString(), true);
            Assert.That(apply.Disabled, Is.False);
            Assert.That(feedback.Visible, Is.False);
        });

        await ClickControl(apply);
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(feedback.Visible, Is.False);
            Assert.That(current.Text, Is.EqualTo((common + 1).ToString()));
            Assert.That(list.ChildCount, Is.EqualTo(1));
            draft.SetText((common + 2).ToString(), true);
            Assert.That(apply.Disabled, Is.True, "Client cooldown must temporarily block a valid new draft.");
        });
        await AdvanceMutationCooldown(clock, power);
        await ClickControl(apply);
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
            Assert.That(current.Text, Is.EqualTo((common + 2).ToString())));

        await AdvanceMutationCooldown(clock, power);
        await ClickControl(window.FindControl<Button>("PowerButton"));
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(draft.Editable, Is.False);
            Assert.That(list.ChildCount, Is.Zero);
            Assert.That(window.FindControl<RichTextLabel>("EmptyMessage").Visible, Is.True);
            Assert.That(current.Text, Is.EqualTo((common + 2).ToString()));
        });
        await CloseBui(Key, ordinary);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
            Assert.That(TryGetBui(Key, out _, ordinary, shouldSucceed: false), Is.False));
    }

    [Test]
    public async Task SameSpeechIsDeliveredOnceOnEachDistinctNumericFrequency()
    {
        var firstMic = await OpenRadio(Common);
        var secondMic = await OpenRadio(Common);
        var firstListener = await OpenRadio(Common);
        var secondListener = await OpenRadio(Common);
        foreach (var radio in new[] { firstMic, secondMic, firstListener, secondListener })
            await Power(radio, true);

        var secondFrequency = 0;
        await Server.WaitAssertion(() => secondFrequency = State(firstMic).Frequency + 1);
        await Tune(secondMic, secondFrequency);
        await Tune(secondListener, secondFrequency);
        await Server.WaitAssertion(() =>
        {
            var a = SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(firstListener));
            var b = SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(secondListener));
            const string phrase = "Two live frequencies";
            void Speak(NetEntity mic, int firstCount, int secondCount)
            {
                // The existing probe filters by source. Point BOTH probes at the
                // currently emitting mic so leakage to a wrong numeric slot is observed.
                a.ExpectedSource = b.ExpectedSource = ToServer(mic);
                SEntMan.EventBus.RaiseLocalEvent(ToServer(mic), new ListenEvent(phrase, SPlayer, "TauCetiBasic"));
                Assert.That(a.Messages, Has.Count.EqualTo(firstCount));
                Assert.That(b.Messages, Has.Count.EqualTo(secondCount));
            }

            Speak(firstMic, 1, 0);
            Speak(secondMic, 1, 1);
            Speak(firstMic, 1, 1);
            Speak(secondMic, 1, 1);
        });
    }

    [Test]
    public async Task LegacyRadioOnlyBridgesTheDefaultSlot()
    {
        var radio = await OpenRadio(Security);
        await Power(radio, true);
        EntityUid native = default;
        EntityUid observer = default;
        var secure = 0;
        await Server.WaitAssertion(() =>
        {
            secure = State(radio).Frequency;
            native = SEntMan.SpawnAtPosition(null, ToServer(PlayerCoords));
            SEntMan.AddComponent<TelecomExemptComponent>(native);
            SEntMan.AddComponent<ActiveRadioComponent>(native).Channels.Add("Security");
            SEntMan.AddComponent<P09RadioProbeComponent>(native).ExpectedSource = ToServer(radio);
            SEntMan.AddComponent<P09RadioProbeComponent>(ToServer(radio)).ExpectedSource = native;
            // Existing privileged observers receive all native channels without listing
            // them individually, but must not receive isolated numeric subfrequencies.
            observer = SEntMan.SpawnAtPosition(null, ToServer(PlayerCoords));
            SEntMan.AddComponent<TelecomExemptComponent>(observer);
            var observerRadio = SEntMan.AddComponent<ActiveRadioComponent>(observer);
            observerRadio.ReceiveAllChannels = true;
            Assert.That(observerRadio.Channels, Is.Empty);
            SEntMan.AddComponent<P09RadioProbeComponent>(observer).ExpectedSource = ToServer(radio);

            Exchange("Default outbound", "Default inbound");
            Assert.That(SEntMan.GetComponent<P09RadioProbeComponent>(native).Messages, Has.Count.EqualTo(1));
            Assert.That(SEntMan.GetComponent<P09RadioProbeComponent>(observer).Messages, Has.Count.EqualTo(1));
            Assert.That(Comp<P09RadioProbeComponent>(radio).Messages, Has.Count.EqualTo(1));
        });

        await Tune(radio, secure + 1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(State(radio).Frequency, Is.EqualTo(secure + 1));
            Exchange("Other slot outbound", "Other slot inbound");
            Assert.That(SEntMan.GetComponent<P09RadioProbeComponent>(native).Messages, Has.Count.EqualTo(1));
            Assert.That(SEntMan.GetComponent<P09RadioProbeComponent>(observer).Messages, Has.Count.EqualTo(1));
            Assert.That(Comp<P09RadioProbeComponent>(radio).Messages, Has.Count.EqualTo(1));
        });

        void Exchange(string outbound, string inbound)
        {
            SEntMan.EventBus.RaiseLocalEvent(ToServer(radio), new ListenEvent(outbound, SPlayer, "TauCetiBasic"));
            SEntMan.System<SharedRadioSystem>().SendRadioMessage(SPlayer, inbound, "Security", native);
        }
    }

    [Test]
    public async Task InitialWindowDoesNotDependOnAClientRequestArrivingAtTheRightTime()
    {
        var ordinary = await Spawn(Common, PlayerCoords);
        var frequency = 0;
        HandheldRadioSnapshotProbeComponent probe = default!;
        HandheldRadioDropRequestsComponent drop = default!;
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(ToServer(ordinary), Key, SPlayer), Is.False);
            frequency = State(ordinary).Frequency;
            drop = SEntMan.AddComponent<HandheldRadioDropRequestsComponent>(ToServer(ordinary));
        });
        await Client.WaitAssertion(() =>
            probe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(ordinary)));

        // The predicted client's initial request can precede the server's UI subscription.
        // Drop ALL ordinary requests, including correctly timed ones, so only authoritative
        // opening can bootstrap the display. Other UI messages continue through normally.
        await Select(ordinary);
        await RunTicks(60);
        await Pair.RunUntilSynced();
        var window = GetWindow<HandheldFrequencyRadioWindow>();
        var current = window.FindControl<Label>("CurrentFrequency");
        var power = window.FindControl<Button>("PowerButton");
        await Client.WaitAssertion(() =>
        {
            Assert.That(probe.Snapshots, Is.Not.Empty);
            Assert.That(probe.Snapshots[^1].Frequency, Is.EqualTo(frequency));
            Assert.That(probe.Snapshots[^1].Powered, Is.False);
            AssertAllowed(probe.Snapshots[^1], Common, false);
            AssertRangeHint(window, Common, false);
            Assert.That(current.Text, Is.EqualTo(frequency.ToString()));
            Assert.That(power.Disabled, Is.False);
            Assert.That(window.FindControl<LineEdit>("FrequencyInput").Editable, Is.False);
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(ordinary), Key, out _), Is.False);
        });

        // Prove the marker really intercepts the intended message without blocking power.
        // This request happens AFTER the initial snapshot assertions, and cannot fix them.
        var before = 0;
        await Server.WaitAssertion(() => before = drop.Count);
        await SendBui(Key, new HandheldRadioRequestStateMessage(), ordinary);
        await Server.WaitAssertion(() => Assert.That(drop.Count, Is.GreaterThan(before)));
        await ClickControl(power);
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(probe.Mutations, Has.Count.EqualTo(1));
            var result = probe.Mutations[^1];
            Assert.That(result.RequestId, Is.Positive);
            Assert.That(result.Accepted, Is.True);
            Assert.That(result.State.Powered, Is.True);
            Rows(result.State, (frequency, 1, false));
            Assert.That(window.FindControl<LineEdit>("FrequencyInput").Editable, Is.True);
        });
    }

    [Test]
    public async Task SnapshotCooldownSurvivesReopeningAndCleansUp()
    {
        var ordinary = await OpenRadio(Common);
        var cooldown = TimeSpan.FromMilliseconds(250);
        await RunTicks(90);
        await Pair.RunUntilSynced();
        var uid = ToServer(ordinary);
        HandheldRadioSnapshotProbeComponent probe = default!;
        await Client.WaitAssertion(() => probe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(ordinary)));

        var firstDeadline = TimeSpan.Zero;
        await Server.WaitAssertion(() =>
        {
            // Client retries are unnecessary noise for this narrowly controlled server
            // lifecycle regression. Explicit local requests still exercise the real
            // authorization and targeted network response handlers.
            SEntMan.AddComponent<HandheldRadioDropRequestsComponent>(uid);
            firstDeadline = Server.Timing.CurTime + cooldown;
            Request();
            SUiSys.CloseUi(uid, Key, SPlayer);
            Assert.That(SUiSys.TryOpenUi(uid, Key, SPlayer), Is.True);
            Request();
            Request();
        });
        await RunTicks(5);
        await Server.WaitAssertion(() => Assert.That(Server.Timing.CurTime, Is.LessThan(firstDeadline)));
        await Client.WaitAssertion(() => Assert.That(probe.Snapshots, Has.Count.EqualTo(1),
            "Rapid close/reopen and explicit request bursts cannot emit additional private snapshots before expiry."));

        // The scheduled open snapshot must reach the client on expiry without an explicit request.
        await AdvancePast(firstDeadline);
        await RunTicks(3);
        await Client.WaitAssertion(() => Assert.That(probe.Snapshots, Has.Count.EqualTo(2),
            "Reopening must eventually receive its own automatic private snapshot."));

        var initialObservedAt = TimeSpan.Zero;
        await Server.WaitAssertion(() =>
        {
            initialObservedAt = Server.Timing.CurTime;
            // The automatic snapshot cannot have been sent before the first deadline.
            // Therefore this request is within its own cooldown even if delivery took a tick.
            Assert.That(initialObservedAt, Is.GreaterThanOrEqualTo(firstDeadline));
            Assert.That(initialObservedAt, Is.LessThan(firstDeadline + cooldown));
            Request();
            Request();
        });
        await RunTicks(5);
        await Client.WaitAssertion(() => Assert.That(probe.Snapshots, Has.Count.EqualTo(2),
            "The automatic initial snapshot at expiry is itself rate-limited."));

        // Its emission time is no later than our observation time, so this guarantees expiry.
        await AdvancePast(initialObservedAt + cooldown);
        var thirdDeadline = TimeSpan.Zero;
        await Server.WaitAssertion(() =>
        {
            thirdDeadline = Server.Timing.CurTime + cooldown;
            Request();

            // Exercise the real detach/reattach events between two explicit requests in the
            // same server tick. The second request cannot rely on expiration of the first budget.
            Server.PlayerMan.SetAttachedEntity(ServerSession!, null);
            Server.PlayerMan.SetAttachedEntity(ServerSession!, SPlayer);
            if (!SUiSys.IsUiOpen(uid, Key, SPlayer))
                Assert.That(SUiSys.TryOpenUi(uid, Key, SPlayer), Is.True);
            Assert.That(Server.Timing.CurTime, Is.LessThan(thirdDeadline));
            Request();
        });
        await RunTicks(3);
        await Server.WaitAssertion(() => Assert.That(Server.Timing.CurTime, Is.LessThan(thirdDeadline),
            "The old cooldown must not expire before these private replies arrive."));
        await Client.WaitAssertion(() => Assert.That(probe.Snapshots, Has.Count.EqualTo(4),
            "Both the request after expiry and the immediate request after reattachment must receive one private reply."));

        await Server.WaitAssertion(() =>
        {
            // Queue another delayed initial snapshot, then delete the radio before it is due.
            SUiSys.CloseUi(uid, Key, SPlayer);
            Assert.That(SUiSys.TryOpenUi(uid, Key, SPlayer), Is.True);
            SEntMan.DeleteEntity(uid);
        });
        await AdvancePast(thirdDeadline + cooldown);
        await Client.WaitAssertion(() => Assert.That(probe.Snapshots, Has.Count.EqualTo(4),
            "A deleted radio must not publish any delayed initial snapshot."));

        void Request() => SEntMan.EventBus.RaiseLocalEvent(uid,
            new HandheldRadioRequestStateMessage { Actor = SPlayer, UiKey = Key });

        async Task AdvancePast(TimeSpan deadline)
        {
            var remaining = TimeSpan.Zero;
            await Server.WaitAssertion(() => remaining = deadline - Server.Timing.CurTime);
            var ticks = Math.Max(1, (int) Math.Ceiling(remaining.TotalSeconds / Server.Timing.TickPeriod.TotalSeconds) + 1);
            await RunTicks(ticks);
        }
    }

    [Test]
    public async Task MutationBurstIsRateLimitedPerRadioAndResultIsCorrelated()
    {
        var ordinary = await OpenRadio(Common);
        var second = await OpenRadio(Common);
        var restricted = await Spawn(Security, PlayerCoords);
        await Power(ordinary, true);
        await Power(second, true);
        var common = 0;
        var secret = 0;
        await Server.WaitAssertion(() =>
        {
            common = State(ordinary).Frequency;
            secret = State(restricted).Frequency;
        });
        HandheldRadioSnapshotProbeComponent firstProbe = default!;
        HandheldRadioSnapshotProbeComponent secondProbe = default!;
        await Client.WaitAssertion(() =>
        {
            firstProbe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(ordinary));
            secondProbe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(second));
        });
        Assert.That(TryGetBui(Key, out var firstBui, ordinary), Is.True);
        Assert.That(TryGetBui(Key, out var secondBui, second), Is.True);
        await RunTicks(30);

        // All four commands enter the same server tick. The two radios have independent
        // budgets, but tuning and power changes share a budget on an individual radio.
        await Client.WaitPost(() =>
        {
            firstBui!.SendMessage(new HandheldRadioTuneMessage(common + 1, 101));
            firstBui.SendMessage(new HandheldRadioTuneMessage(common + 2, 102));
            firstBui.SendMessage(new HandheldRadioSetPowerMessage(false, 103));
            secondBui!.SendMessage(new HandheldRadioTuneMessage(common + 2, 201));
        });
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            Assert.That(State(ordinary).Frequency, Is.EqualTo(common + 1));
            Assert.That(State(ordinary).Powered, Is.True);
            Assert.That(State(second).Frequency, Is.EqualTo(common + 2));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(firstProbe.Mutations.Select(result => result.RequestId), Is.EqualTo(new[] { 101 }));
            Assert.That(firstProbe.Mutations[0].Accepted, Is.True);
            Assert.That(firstProbe.Mutations[0].State.Frequency, Is.EqualTo(common + 1));
            Assert.That(secondProbe.Mutations.Select(result => result.RequestId), Is.EqualTo(new[] { 201 }));
            Assert.That(secondProbe.Mutations[0].Accepted, Is.True);
        });

        // A processed denial consumes the same budget; the dropped requests produce
        // neither acknowledgements nor a denial flood. After expiry, a no-op is accepted.
        await RunTicks(30);
        await Client.WaitPost(() =>
        {
            firstBui!.SendMessage(new HandheldRadioTuneMessage(secret, 104));
            firstBui.SendMessage(new HandheldRadioTuneMessage(common + 2, 105));
        });
        await RunTicks(20);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(firstProbe.Mutations.Select(result => result.RequestId), Is.EqualTo(new[] { 101, 104 }));
            Assert.That(firstProbe.Mutations[^1].Accepted, Is.False);
            Assert.That(firstProbe.Mutations[^1].State.Frequency, Is.EqualTo(common + 1));
        });
        await Server.WaitAssertion(() => Assert.That(State(ordinary).Frequency, Is.EqualTo(common + 1)));
        await RunTicks(30);
        await SendBui(Key, new HandheldRadioTuneMessage(common + 1, 106), ordinary);
        await Client.WaitAssertion(() =>
        {
            Assert.That(firstProbe.Mutations.Select(result => result.RequestId), Is.EqualTo(new[] { 101, 104, 106 }));
            Assert.That(firstProbe.Mutations[^1].Accepted, Is.True);
            Assert.That(firstProbe.Mutations[^1].State.Frequency, Is.EqualTo(common + 1));
            Assert.That(CUiSys.TryGetUiState<BoundUserInterfaceState>(ToClient(ordinary), Key, out _), Is.False);
        });

        // The server must still reject a crafted direct request for an unavailable
        // frequency. Its result exposes the same permitted plan and state for a closed
        // number and an unassigned number; the request ID is the only distinction.
        await RunTicks(30);
        await SendBui(Key, new HandheldRadioTuneMessage(200, 109), ordinary);
        await Client.WaitAssertion(() =>
        {
            var closed = firstProbe.Mutations.Single(result => result.RequestId == 104);
            var unassigned = firstProbe.Mutations.Single(result => result.RequestId == 109);
            Assert.That(closed.Accepted, Is.False);
            Assert.That(unassigned.Accepted, Is.False);
            AssertAllowed(closed.State, Common, false);
            AssertAllowed(unassigned.State, Common, false);
            Assert.That(unassigned.State.Frequency, Is.EqualTo(closed.State.Frequency));
            Assert.That(unassigned.State.Powered, Is.EqualTo(closed.State.Powered));
            Assert.That(unassigned.State.Emagged, Is.EqualTo(closed.State.Emagged));
            Assert.That(unassigned.State.Frequencies, Is.EqualTo(closed.State.Frequencies));
        });

        // Closing and reopening within the same simulation tick must not bypass the cooldown.
        await RunTicks(30);
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(ordinary);
            SEntMan.EventBus.RaiseLocalEvent(uid, new HandheldRadioTuneMessage(common + 2, 107) { Actor = SPlayer, UiKey = Key });
            Assert.That(State(ordinary).Frequency, Is.EqualTo(common + 2));
            SUiSys.CloseUi(uid, Key, SPlayer);
            Assert.That(SUiSys.TryOpenUi(uid, Key, SPlayer), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(uid, new HandheldRadioSetPowerMessage(false, 108) { Actor = SPlayer, UiKey = Key });
            Assert.That(State(ordinary).Powered, Is.True);
        });
    }

    [Test]
    public async Task ClientWaitsForMatchingMutationAcknowledgement()
    {
        var ordinary = await OpenRadio(Common);
        await Power(ordinary, true);
        await RunTicks(30);
        await Pair.RunUntilSynced();
        var window = GetWindow<HandheldFrequencyRadioWindow>();
        var draft = window.FindControl<LineEdit>("FrequencyInput");
        var apply = window.FindControl<Button>("ApplyButton");
        var power = window.FindControl<Button>("PowerButton");
        await using var clock = await ControlWindowRealTime(window);
        var current = window.FindControl<Label>("CurrentFrequency");
        var feedback = window.FindControl<RichTextLabel>("Feedback");
        HandheldRadioUiState initial = default!;
        HandheldRadioBlockMutationComponent blocker = default!;
        await Server.WaitAssertion(() =>
        {
            initial = State(ordinary);
            blocker = SEntMan.AddComponent<HandheldRadioBlockMutationComponent>(ToServer(ordinary));
        });
        var desired = initial.Frequency + 1;
        await Client.WaitAssertion(() =>
        {
            draft.SetText(desired.ToString(), true);
            Assert.That(apply.Disabled, Is.False);
        });
        await ClickControl(apply);
        await RunTicks(15);
        var requestId = 0;
        await Server.WaitAssertion(() =>
        {
            Assert.That(blocker.RequestIds, Has.Count.EqualTo(1));
            requestId = blocker.RequestIds[0];
            Assert.That(requestId, Is.Positive);
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(power.Disabled, Is.True);
            Assert.That(apply.Disabled, Is.True);
        });

        // Deliberately simulate delayed transport in this client-protocol test. A passive
        // change to exactly the requested value is NOT its acknowledgement; an unrelated
        // result must not apply its state or reveal an unrelated denial.
        var observed = initial with
        {
            Frequency = desired,
            Frequencies = [new HandheldRadioFrequencyRow(desired, 1, false)]
        };
        await Server.WaitPost(() =>
        {
            var uid = ToServer(ordinary);
            SUiSys.ServerSendUiMessage(uid, Key, new HandheldRadioSnapshotMessage(observed), SPlayer);
            SUiSys.ServerSendUiMessage(uid, Key, new HandheldRadioMutationResultMessage(requestId + 1, false, initial), SPlayer);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(current.Text, Is.EqualTo(desired.ToString()));
            Assert.That(feedback.Visible, Is.False);
            Assert.That(power.Disabled, Is.True);
            Assert.That(apply.Disabled, Is.True);
        });

        await Server.WaitPost(() => SUiSys.ServerSendUiMessage(ToServer(ordinary), Key,
            new HandheldRadioMutationResultMessage(requestId, true, observed), SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await AdvanceMutationCooldown(clock, power);
        await Client.WaitAssertion(() =>
        {
            Assert.That(power.Disabled, Is.False, "Only the matching result may release the pending command.");
            Assert.That(current.Text, Is.EqualTo(desired.ToString()));
            Assert.That(feedback.Visible, Is.False);
            draft.SetText((desired + 1).ToString(), true);
            Assert.That(apply.Disabled, Is.False);
        });

        // A duplicate denial for the completed command must not poison the newer draft
        // or reset the confirmed display.
        await Server.WaitPost(() => SUiSys.ServerSendUiMessage(ToServer(ordinary), Key,
            new HandheldRadioMutationResultMessage(requestId, false, initial), SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(current.Text, Is.EqualTo(desired.ToString()));
            Assert.That(draft.Text, Is.EqualTo((desired + 1).ToString()));
            Assert.That(feedback.Visible, Is.False);
            Assert.That(apply.Disabled, Is.False);
        });

        // A genuine matching denial of a well-formed authorized draft can still occur
        // if authority changed since the UI advertised it. It must show neutral feedback.
        await ClickControl(apply);
        await RunTicks(15);
        var deniedId = 0;
        await Server.WaitAssertion(() =>
        {
            Assert.That(blocker.RequestIds, Has.Count.EqualTo(2));
            deniedId = blocker.RequestIds[^1];
            Assert.That(deniedId, Is.Not.EqualTo(requestId));
        });
        await Server.WaitPost(() => SUiSys.ServerSendUiMessage(ToServer(ordinary), Key,
            new HandheldRadioMutationResultMessage(deniedId, false, observed), SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(current.Text, Is.EqualTo(desired.ToString()));
            Assert.That(draft.Text, Is.EqualTo((desired + 1).ToString()));
            Assert.That(feedback.Visible, Is.True);
        });
        await AdvanceMutationCooldown(clock, power);
    }

    [Test]
    public async Task OpenWindowFitsWhenUiScaleIncreases()
    {
        var previousScale = 1f;
        var previousAutoscale = false;
        var capturedSettings = false;
        try
        {
            await Client.WaitPost(() =>
            {
                previousScale = Client.CfgMan.GetCVar(CVars.DisplayUIScale);
                previousAutoscale = Client.CfgMan.GetCVar(CVars.ResAutoScaleEnabled);
                capturedSettings = true;
                Client.CfgMan.SetCVar(CVars.ResAutoScaleEnabled, false);
                Client.CfgMan.SetCVar(CVars.DisplayUIScale, 1f);
            });
            var radio = await OpenRadio(Common);
            await Power(radio, true);
            await RunTicks(30);
            await Pair.RunUntilSynced();
            var window = GetWindow<HandheldFrequencyRadioWindow>();
            // Start at the lower-right corner, where a stale anchor rectangle becomes
            // clipped most obviously when the available logical viewport shrinks.
            await DrainLayout();
            await Client.WaitPost(() => LayoutContainer.SetPosition(window,
                Vector2.Max(window.Parent!.Size - window.Size - new Vector2(4, 4), Vector2.Zero)));
            await DrainLayout();
            await Client.WaitAssertion(() =>
            {
                var root = (WindowRoot) window.Root!;
                TestContext.Out.WriteLine($"At 1x, before change: parent={window.Parent?.Size}, root={root.Size}, position={window.Position}, size={window.Size}");
                AssertInside(window, root);
                Assert.That(window.Position.X, Is.GreaterThan(root.Size.X / 2));
                Assert.That(window.Position.Y + window.Size.Y, Is.GreaterThan(root.Size.Y / 2));
            });

            await Client.WaitPost(() => Client.CfgMan.SetCVar(CVars.DisplayUIScale, 2f));
            await DrainLayout();
            await Client.WaitAssertion(() =>
            {
                var root = (WindowRoot) window.Root!;
                Assert.That(window.UIScale, Is.EqualTo(2f).Within(0.01f));
                Assert.That(root.PixelSize.Y, Is.Positive);
                Assert.That(window.SetSize.Y, Is.LessThan(486f), "The device must shrink to fit the smaller logical viewport.");
                AssertWindowAndControls(root);
            });

            // Restore a larger viewport on the existing window, not a fresh BUI.
            await Client.WaitPost(() => Client.CfgMan.SetCVar(CVars.DisplayUIScale, 1f));
            await DrainLayout();
            await Client.WaitAssertion(() =>
            {
                var root = (WindowRoot) window.Root!;
                Assert.That(window.UIScale, Is.EqualTo(1f).Within(0.01f));
                Assert.That(window.SetSize.X, Is.EqualTo(240f).Within(0.1f));
                Assert.That(window.SetSize.Y, Is.EqualTo(486f).Within(0.1f));
                AssertWindowAndControls(root);
            });

            async Task DrainLayout()
            {
                // Run normal simulation/UI frames first. UserInterfaceManager.FrameUpdate
                // drains DeferAction after layout, so a second frame then arranges new bounds.
                await RunTicks(5);
                for (var pass = 0; pass < 2; pass++)
                {
                    await Client.WaitPost(() =>
                    {
                        Assert.That(window.Root, Is.InstanceOf<WindowRoot>());
                        var root = (WindowRoot) window.Root!;
                        var viewport = root.Window.RenderTarget.Size / root.UIScale;
                        Assert.That(viewport.Y, Is.Positive);
                        // Match the engine's headless root measurement instead of forcing
                        // the radio's own fit method or replacing viewport dimensions.
                        for (Control? control = window; control != null; control = control.Parent)
                        {
                            control.InvalidateMeasure();
                            control.InvalidateArrange();
                        }
                        root.Measure(viewport);
                        root.Arrange(UIBox2.FromDimensions(Vector2.Zero, viewport));
                        TestContext.Out.WriteLine($"Layout pass: scale={window.UIScale}, viewport={viewport}, root={root.Size}, parent={window.Parent?.Size}, requested={window.SetSize}, actual={window.Size}, position={window.Position}");
                    });
                    // Drain any deferred resize and verify actions caused by the layout.
                    await RunTicks(5);
                }
            }

            void AssertWindowAndControls(WindowRoot root)
            {
                AssertInside(window, root);
                foreach (var name in new[] { "DeviceShell", "CloseButton", "PowerButton", "CurrentFrequency", "FrequencyInput", "ApplyButton", "FrequencyScroll" })
                    AssertInside(window.FindControl<Control>(name), window);
            }

            static void AssertInside(Control item, Control container)
            {
                Assert.That(item.PixelSize.X, Is.Positive, $"{item.Name} has no width");
                Assert.That(item.PixelSize.Y, Is.Positive, $"{item.Name} has no height");
                var position = item.GlobalPixelPosition;
                var far = position + item.PixelSize;
                var start = container.GlobalPixelPosition;
                var end = start + container.PixelSize;
                Assert.That(position.X, Is.GreaterThanOrEqualTo(start.X - 1), $"{item.Name} crosses the left edge");
                Assert.That(position.Y, Is.GreaterThanOrEqualTo(start.Y - 1), $"{item.Name} crosses the top edge");
                Assert.That(far.X, Is.LessThanOrEqualTo(end.X + 1), $"{item.Name} crosses the right edge");
                Assert.That(far.Y, Is.LessThanOrEqualTo(end.Y + 1), $"{item.Name} crosses the bottom edge");
            }
        }
        catch (Exception error)
        {
            TestContext.Error.WriteLine($"Handheld radio viewport regression: {error}");
            throw;
        }
        finally
        {
            if (capturedSettings)
            {
                await Client.WaitPost(() =>
                {
                    Client.CfgMan.SetCVar(CVars.ResAutoScaleEnabled, previousAutoscale);
                    Client.CfgMan.SetCVar(CVars.DisplayUIScale, previousScale);
                });
            }
        }
    }

    [Test]
    public async Task PrivateSnapshotsDoNotSignalChangesOnHiddenChannels()
    {
        var ordinary = await OpenRadio(Common);
        var guard = await OpenRadio(Security);
        await Power(ordinary, true);
        await Power(guard, true);
        await Pair.RunUntilSynced();
        var frequency = 0;
        await Server.WaitAssertion(() => frequency = State(ordinary).Frequency);
        HandheldRadioSnapshotProbeComponent probe = default!;
        await Client.WaitAssertion(() =>
            probe = CEntMan.EnsureComponent<HandheldRadioSnapshotProbeComponent>(ToClient(ordinary)));

        await Power(guard, false);
        await Power(guard, true);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
            Assert.That(probe.Snapshots, Is.Empty, "No private message, not merely an unchanged visible list."));

        await Tune(guard, frequency + 1);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(probe.Snapshots, Is.Not.Empty, "A visible change must reach the same live subscriber.");
            Rows(probe.Snapshots[^1], (frequency, 1, false), (frequency + 1, 1, false));
        });

        await CloseBui(Key, guard);
        await Pair.RunUntilSynced();
        var window = GetWindow<HandheldFrequencyRadioWindow>();
        var draft = window.FindControl<LineEdit>("FrequencyInput");
        var current = window.FindControl<Label>("CurrentFrequency");
        var otherRow = window.FindControl<BoxContainer>("FrequencyList").GetChild(1);
        await ClickControl(otherRow);
        await Client.WaitAssertion(() =>
        {
            Assert.That(draft.Text, Is.EqualTo((frequency + 1).ToString()));
            Assert.That(current.Text, Is.EqualTo(frequency.ToString()));
        });

        // Deleting another device changes the visible count but must not overwrite an unapplied draft.
        await Delete(guard);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Rows(probe.Snapshots[^1], (frequency, 1, false));
            Assert.That(draft.Text, Is.EqualTo((frequency + 1).ToString()));
            Assert.That(current.Text, Is.EqualTo(frequency.ToString()));
        });

        await Server.WaitAssertion(() =>
        {
            var nextHolder = SEntMan.SpawnAtPosition("MobHuman", ToServer(PlayerCoords));
            Assert.That(HandSys.TryPickupAnyHand(nextHolder, ToServer(ordinary), checkActionBlocker: false), Is.True);
            // A delayed request from the former viewer no longer has physical access.
            SEntMan.EventBus.RaiseLocalEvent(ToServer(ordinary), new HandheldRadioSetPowerMessage(false) { Actor = SPlayer, UiKey = Key });
            Assert.That(State(ordinary).Powered, Is.True);
        });
        // Access can be lost without any occupancy change; the stale window must close.
        await RunTicks(30);
        await Server.WaitAssertion(() => Assert.That(SUiSys.IsUiOpen(ToServer(ordinary), Key, SPlayer), Is.False));
    }
}

/// <summary>
///     Observes delivered BUI messages on the client entity without accessing the window's private state.
/// </summary>
[RegisterComponent]
public sealed partial class HandheldRadioSnapshotProbeComponent : Component
{
    public readonly List<HandheldRadioUiState> Snapshots = new();
    public readonly List<HandheldRadioMutationResultMessage> Mutations = new();
}

/// <summary>
///     Simulates lost initial client requests on one test radio, without changing production input validation.
/// </summary>
[RegisterComponent]
public sealed partial class HandheldRadioDropRequestsComponent : Component
{
    public int Count;
}

/// <summary>
///     Lets a client-protocol test hold an actual command until it sends explicit simulated replies.
/// </summary>
[RegisterComponent]
public sealed partial class HandheldRadioBlockMutationComponent : Component
{
    public readonly List<int> RequestIds = new();
}

public sealed partial class HandheldRadioSnapshotProbeSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HandheldRadioSnapshotProbeComponent, HandheldRadioSnapshotMessage>(OnSnapshot);
        SubscribeLocalEvent<HandheldRadioSnapshotProbeComponent, HandheldRadioMutationResultMessage>(OnMutation);
        SubscribeLocalEvent<HandheldRadioDropRequestsComponent, BoundUserInterfaceMessageAttempt>(OnRequestAttempt);
        SubscribeLocalEvent<HandheldRadioBlockMutationComponent, BoundUserInterfaceMessageAttempt>(OnMutationAttempt);
    }

    private void OnRequestAttempt(EntityUid uid, HandheldRadioDropRequestsComponent marker, ref BoundUserInterfaceMessageAttempt attempt)
    {
        if (attempt.Message is not HandheldRadioRequestStateMessage)
            return;

        marker.Count++;
        attempt.Cancel();
    }

    private void OnMutationAttempt(EntityUid uid, HandheldRadioBlockMutationComponent blocker, ref BoundUserInterfaceMessageAttempt attempt)
    {
        if (attempt.Message is HandheldRadioTuneMessage tune)
            blocker.RequestIds.Add(tune.RequestId);
        else if (attempt.Message is HandheldRadioSetPowerMessage power)
            blocker.RequestIds.Add(power.RequestId);
        else
            return;

        attempt.Cancel();
    }

    private void OnMutation(EntityUid uid, HandheldRadioSnapshotProbeComponent probe, HandheldRadioMutationResultMessage result)
    {
        probe.Mutations.Add(result);
    }

    private void OnSnapshot(EntityUid uid, HandheldRadioSnapshotProbeComponent probe, HandheldRadioSnapshotMessage message)
    {
        probe.Snapshots.Add(message.State);
    }
}
