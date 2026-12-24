using Content.Trauma.Common.Heretic;
using Robust.Shared.Map;

namespace Content.Arcane.Shared.Photography;

/// <summary>
/// Keeps the travel camera subject to the same visibility rules as other cameras.
/// </summary>
public sealed partial class ScenePhotoVisibilitySystem : EntitySystem
{
    // Enclose the crop at any camera rotation and allow for sprites extending past their origin.
    private const float FrameRadius = ScenePhotoRules.WorldSide * 0.7071068f + 1f;

    [Dependency] private EntityLookupSystem _lookup = default!;

    public bool CanPhotographScene(MapCoordinates center)
    {
        if (center.MapId == MapId.Nullspace)
            return false;

        foreach (var uid in _lookup.GetEntitiesInRange(center, FrameRadius, LookupFlags.Uncontained))
        {
            var ev = new CanSeeOnCameraEvent(uid);
            RaiseLocalEvent(uid, ref ev);
            if (ev.Cancelled)
                return false;
        }

        return true;
    }
}
