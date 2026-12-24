using Robust.Shared.GameStates;

namespace Content.Shared.Mobs.Components;

/// <summary>
/// Temporarily suppresses the soft critical movement penalty.
/// </summary>
[RegisterComponent, NetworkedComponent, UnsavedComponent]
public sealed partial class SoftCritSlowdownSuppressedComponent : Component { }
