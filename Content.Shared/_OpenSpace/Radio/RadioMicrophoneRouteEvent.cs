using Robust.Shared.Prototypes;

namespace Content.Shared.Radio;

/// <summary>
/// Allow a server-side tuner to select a carrier and discriminate multiple physical frequencies
/// on that carrier, without replicating the tuning in the microphone component.
/// </summary>
[ByRefEvent]
public record struct RadioMicrophoneRouteEvent(ProtoId<RadioChannelPrototype> Carrier)
{
    public int? Subfrequency;
    public bool Cancelled;
}
