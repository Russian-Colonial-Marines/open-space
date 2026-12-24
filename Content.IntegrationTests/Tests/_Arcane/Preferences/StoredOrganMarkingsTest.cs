using System.Text.Json;
using Content.Arcane.Common.Preferences;
using Content.Server.Database;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.IntegrationTests.Tests._Arcane.Preferences;

[TestFixture]
public sealed class StoredOrganMarkingsTest
{
    [Test]
    public void JsonNullRemainsDistinctFromTheStringNull()
    {
        using var document = JsonDocument.Parse("""{"empty":null,"literal":"null"}""");
        var node = (MappingDataNode) document.RootElement.ToDataNode();
        Assert.That(((ValueDataNode) node["empty"]).IsNull, Is.True);
        Assert.That(((ValueDataNode) node["literal"]).IsNull, Is.False);
        Assert.That(((ValueDataNode) node["literal"]).Value, Is.EqualTo("null"));
    }

    [Test]
    public void EditingKnownLayersPreservesUnknownLayersAndTheirOrgan()
    {
        using var stored = JsonDocument.Parse("""
            {"Chest":{"Chest":["old-known"],"FutureChest":["keep-me"]},"FutureOrgan":{"FutureLayer":["also-keep-me"]}}
            """);
        var readable = (MappingDataNode) StoredOrganMarkings.ReadKnownLayers(stored.RootElement);
        Assert.That(((MappingDataNode) readable["Chest"]).ContainsKey("Chest"), Is.True);
        Assert.That(((MappingDataNode) readable["Chest"]).ContainsKey("FutureChest"), Is.False);
        Assert.That(((MappingDataNode) readable["FutureOrgan"]).ContainsKey("FutureLayer"), Is.False);

        using var edited = JsonDocument.Parse("""{"Chest":{"Chest":["new-known"]}}""");
        using var written = StoredOrganMarkings.WriteKeepingUnknownLayers(edited.RootElement.ToDataNode(), stored);
        Assert.That(written.RootElement.GetProperty("Chest").GetProperty("Chest")[0].GetString(), Is.EqualTo("new-known"));
        Assert.That(written.RootElement.GetProperty("Chest").GetProperty("FutureChest")[0].GetString(), Is.EqualTo("keep-me"));
        Assert.That(written.RootElement.GetProperty("FutureOrgan").GetProperty("FutureLayer")[0].GetString(), Is.EqualTo("also-keep-me"));
    }

    [Test]
    public void EditingAnotherLayerPreservesFieldsTheOldEditorCannotRead()
    {
        using var stored = JsonDocument.Parse("""
            {"Head":{"Hair":[{"markingId":"TestHair","markingColor":["ff0000"],"futureStyle":{"amount":2}}]},
             "Chest":{"Chest":[{"markingId":"TestChest","markingColor":["ff0000"]}]}}
            """);
        using var edited = JsonDocument.Parse("""
            {"Head":{"Hair":[{"markingId":"TestHair","markingColor":["ff0000"]}]},
             "Chest":{"Chest":[{"markingId":"TestChest","markingColor":["00ff00"]}]}}
            """);
        var changed = new HashSet<(string Organ, string Layer)> { ("Chest", "Chest") };
        using var result = StoredOrganMarkings.WriteKeepingUnknownLayers(edited.RootElement.ToDataNode(), stored, changed);
        Assert.That(result.RootElement.GetProperty("Head").GetProperty("Hair")[0]
            .GetProperty("futureStyle").GetProperty("amount").GetInt32(), Is.EqualTo(2));
        Assert.That(result.RootElement.GetProperty("Chest").GetProperty("Chest")[0]
            .GetProperty("markingColor")[0].GetString(), Is.EqualTo("00ff00"));
    }

    [Test]
    public void WingTipsRoundTripIndependentlyOfHair()
    {
        var row = new Profile { HairGradientData = """{"Style":1}""" };
        var original = CharacterCustomizationDb.Read(row);
        Assert.That(original.WingTipsEnabled, Is.False);
        var edited = original.Clone();
        edited.WingTipsEnabled = true;
        edited.WingTipColor = Color.Red.WithAlpha(0.3f);
        var validated = edited.Validated(false, 32, null);
        Assert.That(validated.WingTipColor, Is.EqualTo(Color.Red));
        Assert.That(original, Is.Not.EqualTo(validated));
        CharacterCustomizationDb.Write(row, validated);
        var saved = CharacterCustomizationDb.Read(row);
        Assert.That(saved, Is.EqualTo(validated));
        Assert.That(saved.HairGradientEnabled, Is.False);
        Assert.That(saved.HairGradientStyle, Is.EqualTo(HairGradientStyle.Split));
    }

    [Test]
    public void GradientAcceptsLegacyNamesAndNullColorsButKeepsNumericStorage()
    {
        var row = new Profile
        {
            HairGradientEnabled = true,
            HairGradientData = """{"style":"Split","colors":[null,"#8844aa"]}""",
        };
        var settings = CharacterCustomizationDb.Read(row);
        Assert.That(settings.HairGradientStyle, Is.EqualTo(HairGradientStyle.Split));
        Assert.That(settings.HairGradientColors.Count, Is.EqualTo(1));

        CharacterCustomizationDb.Write(row, settings);
        using var written = JsonDocument.Parse(row.HairGradientData);
        Assert.That(written.RootElement.GetProperty("Style").ValueKind, Is.EqualTo(JsonValueKind.Number));
    }
}
