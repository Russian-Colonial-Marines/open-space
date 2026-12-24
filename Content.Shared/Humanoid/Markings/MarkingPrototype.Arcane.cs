using Content.Shared.Body; // Arcane
using Robust.Shared.Prototypes; // Arcane

namespace Content.Shared.Humanoid.Markings; // Arcane

// Arcane-Start
public sealed partial class MarkingPrototype
{
    /// <summary>
    /// Ear layers that follow the character's ears-above-hair preference.
    /// </summary>
    [DataField]
    public bool UnderHair { get; private set; }

    /// <summary>
    /// Animated counterpart. Existing paired "Animated" IDs remain supported.
    /// </summary>
    [DataField]
    public ProtoId<MarkingPrototype>? Wagging;

    /// <summary>
    /// A fragment of a parent marking can render only while this organ is present
    /// and has the same marking group as the organ owning the parent.
    /// </summary>
    [DataField]
    public ProtoId<OrganCategoryPrototype>? RequiredOrgan { get; private set; }
}
// Arcane-End
