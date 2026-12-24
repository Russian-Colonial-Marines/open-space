// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared.Teleportation;

/// <summary>
/// Raised on a linked destination before traversal and the anti-bounce timeout.
/// </summary>
[ByRefEvent]
public record struct PortalTeleportAttemptEvent(EntityUid Subject, bool Cancelled = false)
{
    /// <summary>
    /// Include the subject in server audio when traversal was not predicted.
    /// </summary>
    public bool PlayAudioForSubject;
}
