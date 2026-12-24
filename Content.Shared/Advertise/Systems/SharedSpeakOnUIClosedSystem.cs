using SpeakOnUIClosedComponent = Content.Shared.Advertise.Components.SpeakOnUIClosedComponent;

namespace Content.Shared.Advertise.Systems;

public abstract class SharedSpeakOnUIClosedSystem : EntitySystem
{
    public bool TrySetFlag(Entity<SpeakOnUIClosedComponent?> entity, bool value = true)
    {
        if (!Resolve(entity, ref entity.Comp, false)) // Arcane-Edit: This component is optional for shop vendors
            return false;

        entity.Comp.Flag = value;
        Dirty(entity);
        return true;
    }
}
