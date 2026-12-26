using Content.Goobstation.Common.Communications;
using Content.Shared.Power;

namespace Content.OpenSpace.Server.Radio;

public sealed partial class HandheldRadioSystem
{
    private void InitializeRelays()
    {
        SubscribeLocalEvent<TelecomTransmitterComponent, ComponentStartup>(OnRelayStartup);
        SubscribeLocalEvent<TelecomTransmitterComponent, ComponentShutdown>(OnRelayShutdown);
        SubscribeLocalEvent<TelecomTransmitterComponent, MapUidChangedEvent>(OnRelayMoved);
        SubscribeLocalEvent<TelecomTransmitterComponent, MetaFlagRemoveAttemptEvent>(OnRelayRemoveFlag);
        SubscribeLocalEvent<TelecomTransmitterComponent, PowerChangedEvent>(OnRelayPower);
        SubscribeLocalEvent<TelecomTransmitterComponent, EntityPausedEvent>(OnRelayPaused);
        SubscribeLocalEvent<TelecomTransmitterComponent, EntityUnpausedEvent>(OnRelayUnpaused);
    }

    private void OnRelayStartup(Entity<TelecomTransmitterComponent> ent, ref ComponentStartup args)
    {
        _meta.AddFlag(ent, MetaDataFlags.ExtraTransformEvents);
        _viewsDirty = true;
    }

    private void OnRelayShutdown(Entity<TelecomTransmitterComponent> ent, ref ComponentShutdown args)
    {
        _meta.RemoveFlag(ent, MetaDataFlags.ExtraTransformEvents);
        _viewsDirty = true;
    }

    private void OnRelayRemoveFlag(Entity<TelecomTransmitterComponent> ent, ref MetaFlagRemoveAttemptEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ToRemove &= ~MetaDataFlags.ExtraTransformEvents;
    }

    private void OnRelayMoved(Entity<TelecomTransmitterComponent> ent, ref MapUidChangedEvent args) => _viewsDirty = true;

    private void OnRelayPower(Entity<TelecomTransmitterComponent> ent, ref PowerChangedEvent args) => _viewsDirty = true;

    private void OnRelayPaused(Entity<TelecomTransmitterComponent> ent, ref EntityPausedEvent args) => _viewsDirty = true;

    private void OnRelayUnpaused(Entity<TelecomTransmitterComponent> ent, ref EntityUnpausedEvent args) => _viewsDirty = true;
}
