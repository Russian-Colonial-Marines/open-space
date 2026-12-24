// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Arcane.Shared.Implants;
using Content.Shared.Stealth.Components;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Implants;

public sealed partial class TracSignalSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;

    // The shader evaluates light 1 m above the plane; this gives a 1.31 m horizontal cutoff.
    private const float Radius = 1.65f;
    private const float PeakEnergy = 5f;
    private const float Falloff = 2.5f;
    private const double LeadIn = 0.30;
    private const double Period = 0.34;
    private const double Hold = 0.14;
    private const double Fade = 0.08;
    private const int PulseCount = 5;

    private static readonly Color IndicatorColor = Color.FromHex("#FF2218");

    private readonly Dictionary<EntityUid, Signal> _signals = new();
    private readonly List<EntityUid> _finished = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<TracInstalledEvent>(OnInstalled);
    }

    private void OnInstalled(TracInstalledEvent ev)
    {
        if (!TryGetEntity(ev.Target, out var target) || !CanShow(target.Value) || _signals.ContainsKey(target.Value))
            return;

        // Separate client-side light so headlamps and implants on the wearer are never modified.
        var lamp = SpawnAttachedTo(null, new EntityCoordinates(target.Value, new Vector2(0, 0.1f)));
        var light = _lights.EnsureLight(lamp);
        _lights.SetEnabled(lamp, false, light);
        _lights.SetRadius(lamp, Radius, light);
        _lights.SetFalloff(lamp, Falloff, light);
        _lights.SetColor(lamp, IndicatorColor, light);
        _signals.Add(target.Value, new Signal(lamp, _timing.CurTime));
    }

    public override void FrameUpdate(float frameTime)
    {
        foreach (var (target, signal) in _signals)
        {
            var elapsed = (_timing.CurTime - signal.Started).TotalSeconds - LeadIn;
            if (elapsed >= Period * PulseCount || !CanShow(target) || TerminatingOrDeleted(signal.Lamp))
            {
                End(signal);
                _finished.Add(target);
                continue;
            }

            var pulse = (int) (elapsed / Period);
            var position = elapsed - pulse * Period;
            if (elapsed < 0 || position >= Hold + Fade)
            {
                _lights.SetEnabled(signal.Lamp, false);
                continue;
            }

            var energy = PeakEnergy * (float) Math.Min(1, (Hold + Fade - position) / Fade);
            _lights.SetEnergy(signal.Lamp, energy);
            _lights.SetEnabled(signal.Lamp, true);
        }

        foreach (var target in _finished)
            _signals.Remove(target);
        _finished.Clear();
    }

    private bool CanShow(EntityUid target)
    {
        return !TerminatingOrDeleted(target) &&
               TryComp(target, out MetaDataComponent? meta) &&
               !meta.EntityPaused &&
               (meta.Flags & (MetaDataFlags.Detached | MetaDataFlags.InContainer)) == 0 &&
               Transform(target).MapID != MapId.Nullspace &&
               TryComp<SpriteComponent>(target, out var sprite) && sprite.Visible &&
               (!TryComp<StealthComponent>(target, out var stealth) || !stealth.Enabled);
    }

    private void End(Signal signal)
    {
        if (TerminatingOrDeleted(signal.Lamp))
            return;

        _lights.SetEnabled(signal.Lamp, false);
        QueueDel(signal.Lamp);
    }

    public override void Shutdown()
    {
        foreach (var signal in _signals.Values)
            End(signal);
        _signals.Clear();
        base.Shutdown();
    }

    private readonly record struct Signal(EntityUid Lamp, TimeSpan Started);
}
