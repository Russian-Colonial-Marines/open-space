using Robust.Shared.GameStates;

namespace Content.Shared.Forensics.Components;

/// <summary>
/// Used to take a sample of someone's fingerprints.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ForensicPadComponent : Component
{
    // Arcane-Start
    /// <summary>
    /// Accept only a reference print taken from a person, never a trace lifted from an object.
    /// </summary>
    [DataField]
    public bool ControlFingerprintOnly;
    // Arcane-End

    /// <summary>
    /// The amount of time for the pad to be used to take a sample.
    /// </summary>
    [DataField]
    public TimeSpan ScanDelay = TimeSpan.FromSeconds(3.0f);

    [AutoNetworkedField]
    public bool Used;

    /// <summary>
    /// The information acquired from using the forensic pad.
    /// </summary>
    [AutoNetworkedField]
    public String Sample = string.Empty;
}
