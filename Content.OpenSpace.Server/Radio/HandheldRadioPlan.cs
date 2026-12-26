using System.Globalization;
using System.Linq;
using Content.OpenSpace.Shared.Radio;
using Content.Shared.Radio;
using Robust.Shared.Configuration;

namespace Content.OpenSpace.Server.Radio;

/// <summary>
/// Server startup configuration. A band has a default followed by its channel ranges.
/// Unassigned numbers are intentional: an unavailable number does not identify a reserved channel.
/// </summary>
[CVarDefs]
public sealed class HandheldRadioCVars
{
    private const CVar Flags = CVar.SERVERONLY;

    // Provisional game balance; override these in the server configuration before startup.
    public static readonly CVarDef<int> Minimum = CVarDef.Create("handheld_radio.minimum", 100, Flags);
    public static readonly CVarDef<int> Maximum = CVarDef.Create("handheld_radio.maximum", 499, Flags);
    public static readonly CVarDef<string> Common = CVarDef.Create("handheld_radio.common", "145;140-159", Flags);
    public static readonly CVarDef<string> Security = CVarDef.Create("handheld_radio.security", "225;220-229", Flags);
    public static readonly CVarDef<string> Syndicate = CVarDef.Create("handheld_radio.syndicate", "445;440-449", Flags);
}

internal sealed class HandheldRadioPlan
{
    internal sealed record Band(HandheldRadioProfile Profile, int Default, ProtoId<RadioChannelPrototype> Carrier);
    private readonly List<(int Start, int End, Band Band)> _ranges = new();
    private readonly Dictionary<HandheldRadioProfile, Band> _bands = new();
    public int Minimum { get; }
    public int Maximum { get; }
    public bool Valid { get; }

    public HandheldRadioPlan(IConfigurationManager config)
    {
        Minimum = config.GetCVar(HandheldRadioCVars.Minimum);
        Maximum = config.GetCVar(HandheldRadioCVars.Maximum);
        Valid = Minimum > 0 && Maximum >= Minimum
            && Add(HandheldRadioProfile.Common, "Handheld", config.GetCVar(HandheldRadioCVars.Common))
            && Add(HandheldRadioProfile.Security, "Security", config.GetCVar(HandheldRadioCVars.Security))
            && Add(HandheldRadioProfile.Syndicate, "Syndicate", config.GetCVar(HandheldRadioCVars.Syndicate));
    }

    private bool Add(HandheldRadioProfile profile, string carrier, string value)
    {
        var halves = value.Split(';', StringSplitOptions.TrimEntries);
        if (halves.Length != 2 || !ParseNumber(halves[0], out var initial))
            return false;

        var band = new Band(profile, initial, carrier);
        var containsDefault = false;
        foreach (var piece in halves[1].Split(',', StringSplitOptions.TrimEntries))
        {
            var ends = piece.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length is < 1 or > 2 || !ParseNumber(ends[0], out var start)
                || !ParseNumber(ends[^1], out var end) || start < Minimum || end > Maximum || start > end
                || _ranges.Any(range => start <= range.End && end >= range.Start))
                return false;

            containsDefault |= initial >= start && initial <= end;
            _ranges.Add((start, end, band));
        }

        _bands.Add(profile, band);
        return containsDefault;
    }

    private static bool ParseNumber(string text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    public int Default(HandheldRadioProfile profile) =>
        Valid && _bands.TryGetValue(profile, out var band) ? band.Default : 0;

    /// <summary>
    /// Exposes only the configured ranges authorized by the device's server-side access check,
    /// sorted by frequency without revealing the identities or bounds of inaccessible bands.
    /// </summary>
    public HandheldRadioFrequencyRange[] GetAllowedRanges(Func<Band, bool> canUse)
    {
        if (!Valid)
            return [];

        return _ranges
            .Where(range => canUse(range.Band))
            .OrderBy(range => range.Start)
            .Select(range => new HandheldRadioFrequencyRange(range.Start, range.End))
            .ToArray();
    }

    public Band? Find(int frequency)
    {
        if (!Valid || frequency < Minimum || frequency > Maximum)
            return null;

        foreach (var range in _ranges)
        {
            if (frequency >= range.Start && frequency <= range.End)
                return range.Band;
        }

        return null;
    }
}
