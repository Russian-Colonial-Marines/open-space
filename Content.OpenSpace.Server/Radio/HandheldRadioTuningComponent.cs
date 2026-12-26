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

/// <summary>Server-only: tuning belongs to the individual device, not to its holder.</summary>
[RegisterComponent]
public sealed partial class HandheldRadioTuningComponent : Component
{
    [DataField]
    public HandheldRadioProfile Profile = HandheldRadioProfile.Common;

    [DataField, ViewVariables]
    public int Frequency { get; set; }

    internal (MapId Map, int Frequency)? Indexed;
}
