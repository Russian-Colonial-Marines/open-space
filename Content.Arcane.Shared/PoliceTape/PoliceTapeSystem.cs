using Content.Shared.Doors;

namespace Content.Arcane.Shared.PoliceTape;

[RegisterComponent]
public sealed partial class PoliceTapeRollComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class PoliceTapeAttachedComponent : Component
{
    /// <summary>
    /// Overlay attached to this airlock; removed together with the installed tape.
    /// </summary>
    [DataField]
    public EntityUid? Visual;

    /// <summary>
    /// Localization key shown on examination; null while the tape is unsealed.
    /// </summary>
    [DataField]
    public string? StampName;

    /// <summary>
    /// Tint for the seal overlay, independent of the base tape sprite.
    /// </summary>
    [DataField]
    public Color StampColor;
}

[RegisterComponent]
public sealed partial class PoliceTapeVisualComponent : Component;

[Serializable, NetSerializable]
public enum PoliceTapeVisuals : byte
{
    StampColor,
}

public sealed partial class PoliceTapeSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PoliceTapeAttachedComponent, BeforeDoorOpenedEvent>(OnBeforeDoorOpened);
    }

    private static void OnBeforeDoorOpened(Entity<PoliceTapeAttachedComponent> ent, ref BeforeDoorOpenedEvent args)
        => args.Cancel();
}
