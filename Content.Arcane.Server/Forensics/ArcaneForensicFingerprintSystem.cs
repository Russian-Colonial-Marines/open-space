using Content.Arcane.Shared.Forensics;
using Content.Shared._Arcane.Forensics;
using Content.Shared.Access;
using Content.Shared.Access.Systems;
using Content.Shared.Body;
using Content.Shared.Forensics.Components;
using Content.Shared.Forensics.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Station.Systems;
using Content.Shared.StationRecords;
using Content.Shared.StationRecords.Components;
using Content.Shared.StationRecords.Systems;

namespace Content.Arcane.Server.Forensics;

public readonly record struct ForensicFingerprintTrace(string Pattern, bool IsPartial);

/// <summary>
/// Authoritative contact traces and restricted matching against station records.
/// </summary>
public sealed partial class ArcaneForensicFingerprintSystem : EntitySystem
{
    private const int SurfaceLimit = 32;
    private const int CandidateLimit = 8;
    private static readonly ProtoId<AccessLevelPrototype> Security = "Security";
    private static readonly ProtoId<AccessLevelPrototype> Detective = "Detective";

    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private ForensicsSystem _forensics = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private StationRecordsSystem _records = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HandsComponent, HandFingerprintContactEvent>(OnContact);
    }

    private void OnContact(Entity<HandsComponent> entity, ref HandFingerprintContactEvent args)
    {
        if (args.Evidence.Fingerprints.Count >= SurfaceLimit ||
            !TryComp<FingerprintComponent>(entity, out var identity) ||
            string.IsNullOrEmpty(identity.Fingerprint) ||
            _hands.GetActiveHand((entity.Owner, entity.Comp)) is not {} hand ||
            FindHandOrgan(entity, hand) is not {} organ)
            return;

        var visible = HandFingerprint.CodeLength;
        if (!_forensics.CanAccessFingerprint(entity, out var blocker))
        {
            if (!TryComp<FingerprintMaskComponent>(blocker, out var mask) ||
                mask.VisibleFingerprintCharacters <= 0)
                return;

            visible = Math.Min(2, mask.VisibleFingerprintCharacters);
        }

        var code = TryComp<ProstheticFingerprintComponent>(organ, out var prosthetic)
            ? prosthetic.Code ??= _forensics.GenerateFingerprint()
            : HandFingerprint.OrganicCode(identity.Fingerprint, hand);
        args.Evidence.Fingerprints.Add(HandFingerprint.Mask(code, visible));
    }

    private EntityUid? FindHandOrgan(EntityUid body, string handId)
    {
        foreach (var organ in _body.EnumerateOrgans<HandOrganComponent>(body))
        {
            if (organ.Comp2.HandID == handId)
                return organ.Owner;
        }

        return null;
    }

    public IReadOnlyList<ForensicFingerprintTrace> GetTraces(EntityUid uid)
    {
        if (!TryComp<ForensicsComponent>(uid, out var evidence))
            return [];

        var result = new List<ForensicFingerprintTrace>();
        foreach (var pattern in evidence.Fingerprints)
        {
            if (!string.IsNullOrWhiteSpace(pattern))
                result.Add(new ForensicFingerprintTrace(pattern, pattern.Contains('?')));
        }

        return result;
    }

    /// <summary>
    /// The caller must verify that the pattern was already collected by this instrument.
    /// </summary>
    public bool TryApplyTrace(EntityUid target, string pattern)
    {
        if (!HandFingerprint.IsValid(pattern) || HasComp<IgnoresFingerprintsComponent>(target))
            return false;

        var evidence = EnsureComp<ForensicsComponent>(target);
        if (evidence.Fingerprints.Count >= SurfaceLimit || !evidence.Fingerprints.Add(pattern))
            return false;

        Dirty(target, evidence);
        return true;
    }

    /// <summary>
    /// Looks up a full trace or a bounded set of candidates for a fragment in the current station's records.
    /// </summary>
    public IReadOnlyList<string> FindCandidates(EntityUid user, EntityUid scanner, string pattern, out ForensicFingerprintLookup lookup)
        => FindCandidates(user, scanner, pattern, context: null, out lookup);

    /// <summary>
    /// Looks up a full trace or a bounded set of candidates using an ephemeral per-report index of station records.
    /// </summary>
    public IReadOnlyList<string> FindCandidates(EntityUid user, EntityUid scanner, string pattern,
        ForensicFingerprintLookupContext? context, out ForensicFingerprintLookup lookup)
    {
        lookup = ForensicFingerprintLookup.Unavailable;
        if (!HandFingerprint.IsValid(pattern) ||
            _station.GetOwningStation(scanner) is not {} station ||
            _station.GetOwningStation(user) != station ||
            !TryComp<StationRecordsComponent>(station, out var stationRecords))
            return [];

        var access = _access.FindAccessTags(user);
        if (!access.Contains(Security) && !access.Contains(Detective))
            return [];

        var partial = pattern.Contains('?');
        var matches = new HashSet<string>(StringComparer.Ordinal);
        if (context != null)
        {
            foreach (var record in GetOrBuildRecords(context, station, stationRecords))
            {
                if (!(HandFingerprint.Matches(pattern, record.Left) ||
                      HandFingerprint.Matches(pattern, record.Right) ||
                      !partial && HandFingerprint.Matches(pattern, record.Code)))
                    continue;

                matches.Add(record.Name);
                if (matches.Count > CandidateLimit)
                {
                    lookup = ForensicFingerprintLookup.TooMany;
                    return [];
                }
            }
        }
        else
        {
            foreach (var (_, record) in _records.GetRecordsOfType<GeneralStationRecord>((station, stationRecords)))
            {
                if (record.Fingerprint is not {} code ||
                    !(HandFingerprint.Matches(pattern, HandFingerprint.OrganicCode(code, "left")) ||
                      HandFingerprint.Matches(pattern, HandFingerprint.OrganicCode(code, "right")) ||
                      !partial && HandFingerprint.Matches(pattern, code)))
                    continue;

                matches.Add(record.Name);
                if (matches.Count > CandidateLimit)
                {
                    lookup = ForensicFingerprintLookup.TooMany;
                    return [];
                }
            }
        }

        lookup = matches.Count switch
        {
            0 => ForensicFingerprintLookup.NoMatch,
            1 when partial => ForensicFingerprintLookup.Insufficient,
            _ => ForensicFingerprintLookup.Matches,
        };
        return lookup == ForensicFingerprintLookup.Matches ? [.. matches] : [];
    }

    private List<ForensicFingerprintRecord> GetOrBuildRecords(ForensicFingerprintLookupContext context, EntityUid station,
        StationRecordsComponent stationRecords)
    {
        if (context.Records != null && context.Station == station)
            return context.Records;

        var built = new List<ForensicFingerprintRecord>();
        foreach (var (_, record) in _records.GetRecordsOfType<GeneralStationRecord>((station, stationRecords)))
        {
            if (record.Fingerprint is not {} code)
                continue;

            built.Add(new ForensicFingerprintRecord(
                record.Name,
                code,
                HandFingerprint.OrganicCode(code, "left"),
                HandFingerprint.OrganicCode(code, "right")));
        }

        context.Station = station;
        context.Records = built;
        return built;
    }
}

public sealed class ForensicFingerprintLookupContext
{
    internal EntityUid? Station;
    internal List<ForensicFingerprintRecord>? Records;
}

internal readonly record struct ForensicFingerprintRecord(string Name, string Code, string Left, string Right);

/// <summary>
/// One game-only serial trace per actual cybernetic hand, not per wearer.
/// </summary>
[RegisterComponent]
public sealed partial class ProstheticFingerprintComponent : Component
{
    internal string? Code;
}
