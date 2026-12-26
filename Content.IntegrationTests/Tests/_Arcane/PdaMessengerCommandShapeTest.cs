#nullable enable
using Content.Arcane.Server.PdaMessenger;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.IntegrationTests.Tests._Arcane;

[TestFixture]
public sealed class PdaMessengerCommandShapeTest
{
    [Test]
    public void DefinedActionsAllowEmptyText()
    {
        foreach (var action in Enum.GetValues<PdaMessengerAction>())
        {
            var command = new PdaMessengerCommand(action, "conversation");
            Assert.That(PdaMessengerCartridgeSystem.HasValidCommandShape(command), Is.True, action.ToString());
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RequiredStringMustBePresent(bool missingConversation)
    {
        var command = new PdaMessengerCommand(PdaMessengerAction.Edit,
            missingConversation ? null! : "conversation", 1, missingConversation ? "" : null!);

        Assert.That(PdaMessengerCartridgeSystem.HasValidCommandShape(command), Is.False);
    }
}
