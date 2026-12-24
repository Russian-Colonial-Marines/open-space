using System.Diagnostics.CodeAnalysis;
using Content.Shared.Preferences;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared.Roles;

public static class JobRequirements
{
    /// <summary>
    /// Checks if the requirements of the job are met by the provided play-times.
    /// </summary>
    /// <param name="job"> The job to test. </param>
    /// <param name="playTimes"> The playtimes used for the check. </param>
    /// <param name="reason"> If the requirements were not met, details are provided here. </param>
    /// <returns>Returns true if all requirements were met or there were no requirements.</returns>
    public static bool TryRequirementsMet(
        JobPrototype job,
        IReadOnlyDictionary<string, TimeSpan> playTimes,
        [NotNullWhen(false)] out FormattedMessage? reason,
        IEntityManager entManager,
        IPrototypeManager protoManager,
        // Arcane-Edit-Start
        HumanoidCharacterProfile? profile,
        bool ignoreUpperPlaytimeLimits = false,
        bool hasJobPlaytimeUnlock = false)
        // Arcane-Edit-End
    {
        var sys = entManager.System<SharedRoleSystem>();
        var requirements = sys.GetRoleRequirements(job);
        // Arcane-Edit-Start
        return TryRequirementsMet(requirements, playTimes, out reason, entManager, protoManager, profile,
            ignoreUpperPlaytimeLimits, hasJobPlaytimeUnlock && job.AllowPlaytimeUnlock);
        // Arcane-Edit-End
    }

    /// <summary>
    /// Checks if the list of requirements are met by the provided play-times.
    /// </summary>
    /// <param name="requirements"> The requirements to test. </param>
    /// <param name="playTimes"> The playtimes used for the check. </param>
    /// <param name="reason"> If the requirements were not met, details are provided here. </param>
    /// <returns>Returns true if all requirements were met or there were no requirements.</returns>
    public static bool TryRequirementsMet(
        HashSet<JobRequirement>? requirements,
        IReadOnlyDictionary<string, TimeSpan> playTimes,
        [NotNullWhen(false)] out FormattedMessage? reason,
        IEntityManager entManager,
        IPrototypeManager protoManager,
        // Arcane-Edit-Start
        HumanoidCharacterProfile? profile,
        bool ignoreUpperPlaytimeLimits = false,
        bool ignoreJobPlaytime = false)
        // Arcane-Edit-End
    {
        reason = null;
        if (requirements == null)
            return true;

        foreach (var requirement in requirements)
        {
            // Arcane-Start
            if (requirement.ShouldSkipPlaytime(ignoreUpperPlaytimeLimits, ignoreJobPlaytime))
                continue;
            // Arcane-End
            if (!requirement.Check(entManager, protoManager, profile, playTimes, out reason))
                return false;
        }

        return true;
    }
}

/// <summary>
/// Abstract class for playtime and other requirements for role gates.
/// </summary>
[ImplicitDataDefinitionForInheritors]
[Serializable, NetSerializable]
public abstract partial class JobRequirement
{
    [DataField]
    public bool Inverted;

    // Arcane-Start
    /// <summary>
    /// Applies the relevant playtime exemption without skipping age, species, or trait checks.
    /// </summary>
    /// <param name="ignoreUpperLimits">Whether the slot ignores only inverted playtime limits.</param>
    /// <param name="ignoreJobPlaytime">Whether an eligible station job waives all playtime requirements.</param>
    public bool ShouldSkipPlaytime(bool ignoreUpperLimits, bool ignoreJobPlaytime) =>
        (ignoreJobPlaytime || ignoreUpperLimits && Inverted) &&
        this is RoleTimeRequirement or DepartmentTimeRequirement or OverallPlaytimeRequirement;
    // Arcane-End

    public abstract bool Check(
        IEntityManager entManager,
        IPrototypeManager protoManager,
        HumanoidCharacterProfile? profile,
        IReadOnlyDictionary<string, TimeSpan> playTimes,
        [NotNullWhen(false)] out FormattedMessage? reason);
}
