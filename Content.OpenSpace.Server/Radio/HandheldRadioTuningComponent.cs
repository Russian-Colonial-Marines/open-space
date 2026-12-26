using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.ViewVariables;

namespace Content.OpenSpace.Server.Radio;

public enum HandheldRadioProfile : byte
{
    Common,
    Security,
    Syndicate,
}

/// <summary>
/// Server-only: tuning belongs to the individual device, not to its holder.
/// </summary>
[RegisterComponent]
public sealed partial class HandheldRadioTuningComponent : Component
{
    /// <summary>
    /// Determines the radio's default frequency and which restricted band it may use before being emagged.
    /// All profiles may use the common band.
    /// </summary>
    [DataField]
    public HandheldRadioProfile Profile = HandheldRadioProfile.Common;

    /// <summary>
    /// The currently tuned frequency, initially configured through the prototype.
    /// A value of zero selects the configured default frequency for <see cref="Profile"/> when the map is initialized.
    /// </summary>
    [DataField, ViewVariables]
    public int Frequency { get; set; }

    internal (MapId Map, int Frequency)? Indexed;
}
