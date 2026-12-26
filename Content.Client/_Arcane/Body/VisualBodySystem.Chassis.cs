using Content.Shared.Body;
using Content.Shared.Humanoid;
using Robust.Client.Graphics;

namespace Content.Client.Body;

public sealed partial class VisualBodySystem
{
    private void SetOrganBaseSprite(Entity<VisualOrganComponent> organ, EntityUid target, int index,
        VisualOrganMarkingsComponent? markings = null)
    {
        if (organ.Comp.MarkingReplacesBase && organ.Comp.Layer is HumanoidVisualLayers primary &&
            Resolve(organ.Owner, ref markings, false) && markings.Markings.TryGetValue(primary, out var selected))
        {
            foreach (var marking in selected)
            {
                if (!_marking.TryGetMarking(marking, out var proto) ||
                    proto.GroupWhitelist?.Contains(markings.MarkingData.Group) != true)
                    continue;

                // Clearing the state preserves clothing visibility on the marking's anchor.
                _sprite.LayerSetRsiState(target, index, RSI.StateId.Invalid);
                return;
            }
        }

        _sprite.LayerSetData(target, index, organ.Comp.Data);
    }
}
