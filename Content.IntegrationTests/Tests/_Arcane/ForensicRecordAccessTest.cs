using System.Linq;
using Content.Arcane.Server.Forensics;
using Content.Arcane.Shared.Forensics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Station.Systems;
using Content.Shared._Arcane.Forensics;
using Content.Shared.Inventory;
using Content.Shared.StationRecords;
using Content.Shared.StationRecords.Components;
using Content.Shared.StationRecords.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ForensicRecordAccessTest : InteractionTest
{
    [Test]
    public async Task FingerprintLookupRequiresCurrentDetectiveAccessOnTheSameStation()
    {
        await Server.WaitAssertion(() =>
        {
            var position = MapData.GridCoords.Offset(new Vector2(0.5f, 0.5f));
            var station = SEntMan.SpawnAttachedTo(new EntProtoId("NanotrasenCentralCommand"), position);
            var stations = SEntMan.System<ServerStationSystem>();
            stations.AddGridToStation(station, MapData.Grid);
            var scanner = SEntMan.SpawnAttachedTo(new EntProtoId("ForensicScanner"), position);
            var detective = SEntMan.SpawnAttachedTo(new EntProtoId("MobHuman"), position);
            var visitor = SEntMan.SpawnAttachedTo(new EntProtoId("MobHuman"), position);
            var card = SEntMan.SpawnAttachedTo(new EntProtoId("DetectiveIDCard"), position);
            var inventory = SEntMan.System<InventorySystem>();
            Assert.That(inventory.TryEquip(detective, card, "id", force: true), Is.True);
            Assert.That(stations.GetOwningStation(detective), Is.EqualTo(station));
            Assert.That(stations.GetOwningStation(visitor), Is.EqualTo(station));
            Assert.That(stations.GetOwningStation(scanner), Is.EqualTo(station));

            var fixtureIdentities = Enumerable.Range(1, 160).Select(value => $"{value:X32}").ToArray();
            var colliding = fixtureIdentities.GroupBy(identity => HandFingerprint.OrganicCode(identity, "left")[0])
                .First(group => group.Count() >= 9).Take(9).ToArray();
            var pattern = HandFingerprint.Mask(HandFingerprint.OrganicCode(colliding[0], "left"), 1);
            var unrelated = fixtureIdentities.First(identity =>
                !HandFingerprint.Matches(pattern, HandFingerprint.OrganicCode(identity, "left")) &&
                !HandFingerprint.Matches(pattern, HandFingerprint.OrganicCode(identity, "right")));
            var fingerprints = SEntMan.System<ArcaneForensicFingerprintSystem>();
            var left = HandFingerprint.OrganicCode(colliding[0], "left");
            var right = HandFingerprint.OrganicCode(colliding[0], "right");
            Assert.That(SEntMan.HasComponent<StationRecordsComponent>(station), Is.False);
            Assert.That(fingerprints.FindCandidates(detective, scanner, left, out var lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Unavailable));
            Assert.That(fingerprints.FindCandidates(detective, scanner, pattern, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Unavailable));

            SEntMan.EnsureComponent<StationRecordsComponent>(station);
            Assert.That(fingerprints.FindCandidates(detective, scanner, left, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.NoMatch));

            var records = SEntMan.System<StationRecordsSystem>();
            records.AddRecordEntry(station, new GeneralStationRecord { Name = "Matching A", Fingerprint = colliding[0] });
            records.AddRecordEntry(station, new GeneralStationRecord { Name = "Matching B", Fingerprint = colliding[1] });
            records.AddRecordEntry(station, new GeneralStationRecord { Name = "Non-matching", Fingerprint = unrelated });

            Assert.That(fingerprints.FindCandidates(visitor, scanner, left, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Unavailable));
            Assert.That(fingerprints.FindCandidates(detective, scanner, left, out lookup), Is.EqualTo(new[] { "Matching A" }));
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Matches));
            Assert.That(fingerprints.FindCandidates(detective, scanner, right, out lookup), Is.EqualTo(new[] { "Matching A" }));
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Matches));
            Assert.That(fingerprints.FindCandidates(detective, scanner, pattern, out lookup),
                Is.EquivalentTo(new[] { "Matching A", "Matching B" }));
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Matches));

            var fullView = new ForensicFingerprintView(left, false, ForensicFingerprintLookup.Matches, ["Matching A"]);
            Assert.That(ForensicReportText.FormatFingerprint(fullView, includeFullLookup: true), Does.Contain("Matching A"));
            Assert.That(ForensicReportText.FormatFingerprint(fullView, includeFullLookup: false), Does.Not.Contain("Matching A"));

            var partialView = new ForensicFingerprintView(pattern, true, ForensicFingerprintLookup.Matches, ["Matching A", "Matching B"]);
            var partialReport = ForensicReportText.FormatFingerprint(partialView, includeFullLookup: false);
            Assert.That(partialReport, Does.Match(@"1\D+32").And.Not.Contain("?"));

            var singleFragment = HandFingerprint.Mask(left, 31);
            Assert.That(fingerprints.FindCandidates(detective, scanner, singleFragment, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Insufficient));

            var absent = fixtureIdentities.First(identity => identity != unrelated && !colliding.Contains(identity));
            var absentTrace = HandFingerprint.OrganicCode(absent, "left");
            Assert.That(fingerprints.FindCandidates(detective, scanner, absentTrace, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.NoMatch));

            for (var index = 2; index < colliding.Length; index++)
            {
                records.AddRecordEntry(station, new GeneralStationRecord
                {
                    Name = $"Matching {index + 1}",
                    Fingerprint = colliding[index],
                });
            }

            Assert.That(fingerprints.FindCandidates(detective, scanner, pattern, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.TooMany));

            Assert.That(inventory.TryUnequip(detective, "id", force: true), Is.True);
            Assert.That(fingerprints.FindCandidates(detective, scanner, left, out lookup), Is.Empty);
            Assert.That(lookup, Is.EqualTo(ForensicFingerprintLookup.Unavailable));
        });
    }
}
