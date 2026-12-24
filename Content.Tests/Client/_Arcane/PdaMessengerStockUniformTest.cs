using Content.Arcane.Client.PdaMessenger;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using NUnit.Framework;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.Tests.Client;

[TestFixture]
public sealed class PdaMessengerStockUniformTest : ContentUnitTest
{
    private IPrototypeManager _prototypes;

    [OneTimeSetUp]
    public void LoadUniforms()
    {
        IoCManager.Resolve<ISerializationManager>().Initialize();
        _prototypes = IoCManager.Resolve<IPrototypeManager>();
        _prototypes.Initialize();
        _prototypes.LoadString("""
            - type: playTimeTracker
              id: PortraitTestJob
            - type: job
              id: PortraitFixed
              name: portrait-test-job
              playTimeTracker: PortraitTestJob
              startingGear: PortraitFixedGear
            - type: startingGear
              id: PortraitFixedGear
              equipment:
                jumpsuit: PortraitFixedUniform
            - type: job
              id: PortraitDefault
              name: portrait-test-job
              playTimeTracker: PortraitTestJob
            - type: roleLoadout
              id: JobPortraitFixed
              groups: [PortraitTestUniforms]
            - type: roleLoadout
              id: JobPortraitDefault
              groups: [PortraitTestUniforms]
            - type: loadoutGroup
              id: PortraitTestUniforms
              name: portrait-test-uniforms
              loadouts: [PortraitTestDefault]
            - type: loadout
              id: PortraitTestDefault
              equipment:
                jumpsuit: PortraitDefaultUniform
            """);
        _prototypes.ResolveResults();
    }

    [TestCase("PortraitFixed", "PortraitFixedUniform")]
    [TestCase("PortraitDefault", "PortraitDefaultUniform")]
    public void PicksFixedGearOrFallsBackToDefaultLoadout(string jobId, string expected)
    {
        ProtoId<JobPrototype> job = jobId;
        Assert.That(PdaMessengerPortraitControl.StockJumpsuit(_prototypes, _prototypes.Index(job),
            new HumanoidCharacterProfile()), Is.EqualTo(expected));
    }
}
