namespace Content.Arcane.Shared.Forensics;

/// <summary>
/// The physical type of collector, also used for client-side slot whitelists.
/// </summary>
[RegisterComponent]
public sealed partial class ArcaneFieldSampleComponent : Component
{
    /// <summary>
    /// Selects which trace categories this single-use collector can retain.
    /// </summary>
    [DataField(required: true)]
    public ForensicSourceKind Kind;

    /// <summary>
    /// Time the user must hold the tool in place before it captures any traces.
    /// </summary>
    [DataField]
    public TimeSpan CollectionDelay = TimeSpan.FromSeconds(2);
}
