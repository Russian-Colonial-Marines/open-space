// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Trauma.Common.StationEvents;

/// <summary>
/// Raised on the scheduler after it adds a rule to the round. <!-- Arcane-Edit: Rule starts > Scheduler adds a rule. -->
/// </summary>
[ByRefEvent]
public record struct RuleScheduledEvent();
