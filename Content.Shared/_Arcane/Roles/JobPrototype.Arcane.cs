using Robust.Shared.Prototypes;

namespace Content.Shared.Roles;

public sealed partial class JobPrototype
{
    /// <summary>
    /// Titles a player can pick for this job instead of its name, shown on the ID card and station records.
    /// </summary>
    [DataField]
    public HashSet<ProtoId<JobAlternateTitlePrototype>> AlternateTitles { get; private set; } = [];

    /// <summary>
    /// Whether the Discord role can waive this job's playtime requirements.
    /// </summary>
    [DataField]
    public bool AllowPlaytimeUnlock { get; private set; } = true;
}
