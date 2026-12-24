#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using YamlDotNet.RepresentationModel;

namespace Content.Tests.Shared._Arcane.Pda;

[TestFixture]
public sealed class NanoMaxProvisioningTest
{
    private const string Rings = "ArcaneRingsCartridge";
    private const string Gallery = "NanoGalleryCartridge";
    private const string NanoChat = "NanoChatCartridge";
    private const string Messenger = "PdaMessengerCartridge";

    [Test]
    public void StockPdasKeepTheirExpectedNanoMaxAndFitBothArcaneApps()
    {
        var prototypes = ReadEntities("CorePda").Concat(ReadEntities("GoobPda"))
            .ToDictionary(entity => Get<YamlScalarNode>(entity, "id")!.Value!);

        string[] Programs(string id)
        {
            var selection = Find<YamlMappingNode>(id, "EntityTableContainerFill",
                component => Get<YamlMappingNode>(Get<YamlMappingNode>(component, "containers"), "preinstalled-program-container"));
            return Get<YamlSequenceNode>(selection, "children")!.Children.Cast<YamlMappingNode>()
                .Select(child => Get<YamlScalarNode>(child, "id")!.Value!).ToArray();
        }

        T? Find<T>(string id, string componentType, Func<YamlMappingNode, T?> select) where T : class
        {
            if (!prototypes.TryGetValue(id, out var entity))
                return null;

            var components = Get<YamlSequenceNode>(entity, "components");
            if (components?.Children.Cast<YamlMappingNode>().FirstOrDefault(component =>
                    Get<YamlScalarNode>(component, "type")?.Value == componentType) is { } own &&
                select(own) is { } value)
                return value;

            var parent = Get<YamlNode>(entity, "parent");
            if (parent is YamlScalarNode scalar)
                return Find(scalar.Value!, componentType, select);

            return (parent as YamlSequenceNode)?.Children.Cast<YamlScalarNode>()
                .Select(node => Find(node.Value!, componentType, select)).FirstOrDefault(result => result != null);
        }

        string[] CheckApps(string id, bool checkCapacity)
        {
            var apps = Programs(id);
            Assert.That(apps, Is.Unique, id);
            if (checkCapacity)
            {
                var capacity = Find<YamlScalarNode>(id, "CartridgeLoader",
                    component => Get<YamlScalarNode>(component, "diskSpace"));
                Assert.That(capacity, Is.Not.Null, id);
                Assert.That(apps.Length, Is.LessThanOrEqualTo(int.Parse(capacity!.Value!, CultureInfo.InvariantCulture)), id);
            }
            return apps;
        }

        Assert.Multiple(() =>
        {
            foreach (var id in new[] { "PassengerPDA", "NavyCaptainPDA", "HighCommandPDA", "SyndiOperativePDA" })
            {
                var expected = id is "NavyCaptainPDA" or "HighCommandPDA" ? Messenger : NanoChat;
                Assert.That(Programs(id).Where(app => app is NanoChat or Messenger), Is.EqualTo(new[] { expected }), id);
            }

            foreach (var id in new[] { "BasePDA", "BaseSecurityPDA", "BaseMedicalPDA", "QuartermasterPDA", "SalvagePDA",
                         "HoSPDA", "DetectivePDA", "BrigmedicPDA", "NavyCaptainPDA", "HighCommandPDA" })
            {
                var apps = CheckApps(id, checkCapacity: true);
                Assert.That(apps, Does.Contain(Gallery), id);
                Assert.That(apps, Does.Contain(Rings), id);
            }

            foreach (var id in new[] { "MimePDA", "CentcomPDA", "AdminPDA", "SyndiPDA", "SyndiCorpsmanPDA", "ERTLeaderPDA" })
            {
                var apps = CheckApps(id, checkCapacity: false);
                Assert.That(apps, Does.Not.Contain(Gallery), id);
                Assert.That(apps, Does.Contain(Rings), id);
            }
        });
    }

    private static T? Get<T>(YamlMappingNode? map, string key) where T : YamlNode
        => map != null && map.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node as T : null;

    private static IEnumerable<YamlMappingNode> ReadEntities(string asset)
    {
        using var resource = typeof(NanoMaxProvisioningTest).Assembly.GetManifestResourceStream($"NanoMaxPrototypes.{asset}.yml")
            ?? throw new InvalidOperationException($"Missing embedded PDA prototype resource: {asset}");
        using var reader = new StreamReader(resource);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return ((YamlSequenceNode) yaml.Documents.Single().RootNode).Children.Cast<YamlMappingNode>();
    }
}
