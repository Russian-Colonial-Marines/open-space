using Content.Arcane.Shared.Vehicles;
using Content.Goobstation.Shared.Vehicles;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Vehicles;

/// <summary>
/// Shows exhaust using the synchronized engine state without creating server entities.
/// </summary>
public sealed partial class PitbikeExhaustSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;

    private static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PuffLifetime = TimeSpan.FromSeconds(1.2);
    private readonly Queue<(EntityUid Puff, TimeSpan Expires)> _puffs = new();
    private TimeSpan _nextPulse;

    /// <inheritdoc />
    public override void FrameUpdate(float frameTime)
    {
        var now = _timing.RealTime;
        // Match the frame clock used to spawn effects, even when simulation is paused or falling behind.
        while (_puffs.TryPeek(out var expired) && expired.Expires <= now)
        {
            _puffs.Dequeue();
            if (!TerminatingOrDeleted(expired.Puff))
                Del(expired.Puff);
        }

        if (now < _nextPulse)
            return;

        _nextPulse = now + PulseInterval;
        var bikes = EntityQueryEnumerator<PitbikeComponent, VehicleComponent, TransformComponent, MetaDataComponent>();
        while (bikes.MoveNext(out var uid, out var bike, out var vehicle, out var transform, out var meta))
        {
            if (!vehicle.EngineRunning || TerminatingOrDeleted(uid)
                || (meta.Flags & (MetaDataFlags.Detached | MetaDataFlags.InContainer)) != 0
                || transform.MapID == MapId.Nullspace)
                continue;

            // The painted exhaust is offset differently on opposite sides of the sprite.
            var offset = transform.LocalRotation.GetCardinalDir() switch
            {
                Direction.East => new Vector2(-14f, -1f),
                Direction.West => new Vector2(10f, -7f),
                _ => new Vector2(5f, -4f),
            };
            var puff = SpawnAtPosition(bike.ExhaustEffect, transform.Coordinates.Offset(offset / 32f));
            _puffs.Enqueue((puff, now + PuffLifetime));
        }
    }
}
