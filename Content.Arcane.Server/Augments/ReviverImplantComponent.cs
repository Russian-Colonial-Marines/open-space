// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Arcane.Server.Augments;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ReviverImplantComponent : Component
{
    /// <summary>
    /// Delay between treatment ticks.
    /// </summary>
    [DataField]
    public TimeSpan HealInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Bleeding reduction per treatment tick while incapacitated.
    /// </summary>
    [DataField]
    public float BleedReduction = 1f;

    /// <summary>
    /// Maximum damage removed per group in one tick.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<DamageGroupPrototype>, FixedPoint2> Heal = new();

    /// <summary>
    /// Recharge time incurred per group actually healed.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<DamageGroupPrototype>, TimeSpan> HealCost = new();

    /// <summary>
    /// Initial delay before the first resuscitation attempt.
    /// </summary>
    [DataField]
    public TimeSpan ReviveDelay = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Minimum delay before another successful resuscitation.
    /// </summary>
    [DataField]
    public TimeSpan ReviveRetryDelay = TimeSpan.FromSeconds(16);

    /// <summary>
    /// Recharge time incurred for a successful resuscitation.
    /// </summary>
    [DataField]
    public TimeSpan ReviveCost = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Extra recharge time after an EMP, including during treatment.
    /// </summary>
    [DataField]
    public TimeSpan EmpPenalty = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Sound played when resuscitation succeeds.
    /// </summary>
    [DataField]
    public SoundSpecifier ReviveSound = new SoundPathSpecifier("/Audio/Items/Defib/defib_zap.ogg");

    /// <summary>
    /// Recharge time accrued in this treatment cycle.
    /// </summary>
    [DataField]
    public TimeSpan Cost;

    /// <summary>
    /// Earliest next treatment tick.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextHeal;

    /// <summary>
    /// Earliest resuscitation attempt; null outside treatment.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan? ReviveAt;

    /// <summary>
    /// End of the recovery window for breathing and natural blood regeneration after waking.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan? SupportUntil;

    /// <summary>
    /// Earliest start of another treatment cycle.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan CooldownUntil;
}
