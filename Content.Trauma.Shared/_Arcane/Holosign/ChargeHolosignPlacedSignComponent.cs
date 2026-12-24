namespace Content.Trauma.Shared.Holosign;

[RegisterComponent, Access(typeof(ChargeHolosignSystem))]
public sealed partial class ChargeHolosignPlacedSignComponent : Component
{
    public EntityUid Projector;
}
