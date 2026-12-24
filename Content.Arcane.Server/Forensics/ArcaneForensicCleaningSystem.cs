using Content.Shared._Arcane.Forensics;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Forensics.Components;
using Content.Shared.Item;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Forensics;

/// <summary>
/// Tracks a temporary indication of which cleaning agent last removed prints.
/// </summary>
public sealed partial class ArcaneForensicCleaningSystem : EntitySystem
{
    private static readonly ProtoId<ReagentPrototype> SpaceCleaner = "SpaceCleaner";
    private static readonly TimeSpan SoapLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CleanerLifetime = TimeSpan.FromMinutes(3);

    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ForensicsComponent, ForensicPrintsCleanedEvent>(OnPrintsCleaned);
        SubscribeLocalEvent<ForensicsComponent, ReactionEntityEvent>(OnReagentTouched);
    }

    private void OnPrintsCleaned(Entity<ForensicsComponent> ent, ref ForensicPrintsCleanedEvent args)
    {
        if (args.Agent == ForensicCleaningAgent.Soap)
            SetTrace(ent, args.Agent, SoapLifetime);
    }

    private void OnReagentTouched(Entity<ForensicsComponent> ent, ref ReactionEntityEvent args)
    {
        if (args.Method != ReactionMethod.Touch || args.Reagent.ID != SpaceCleaner.Id ||
            args.ReagentQuantity.Quantity <= 0 || !HasComp<ItemComponent>(ent) || ent.Comp.Fingerprints.Count == 0)
            return;

        ent.Comp.Fingerprints.Clear();
        Dirty(ent);
        SetTrace(ent, ForensicCleaningAgent.SpaceCleaner, CleanerLifetime);
    }

    private void SetTrace(EntityUid item, ForensicCleaningAgent agent, TimeSpan lifetime)
    {
        var trace = EnsureComp<ArcaneForensicCleaningTraceComponent>(item);
        trace.Agent = agent;
        trace.ExpiresAt = _timing.CurTime + lifetime;
    }

    /// <summary>
    /// Returns the active trace at the time of this survey or collection.
    /// </summary>
    public ForensicCleaningAgent GetActiveTrace(EntityUid item)
        => TryComp<ArcaneForensicCleaningTraceComponent>(item, out var trace) && _timing.CurTime < trace.ExpiresAt
            ? trace.Agent
            : ForensicCleaningAgent.None;
}

[RegisterComponent]
public sealed partial class ArcaneForensicCleaningTraceComponent : Component
{
    internal ForensicCleaningAgent Agent;
    internal TimeSpan ExpiresAt;
}
