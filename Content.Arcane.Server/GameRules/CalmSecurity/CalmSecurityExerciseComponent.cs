using Robust.Shared.Map;

namespace Content.Arcane.Server.GameRules.CalmSecurity;

/// <summary>
/// Stores the training case prototype, announcement, and chosen spawn location.
/// </summary>
[RegisterComponent, Access(typeof(CalmSecurityExerciseSystem))]
public sealed partial class CalmSecurityExerciseComponent : Component
{
    [DataField(required: true)]
    public EntProtoId CasePrototype;

    [DataField(required: true)]
    public LocId Announcement;

    public EntityCoordinates? CaseLocation;
}
