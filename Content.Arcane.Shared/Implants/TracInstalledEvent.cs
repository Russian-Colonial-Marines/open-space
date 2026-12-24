// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Implants;

[Serializable, NetSerializable]
public sealed class TracInstalledEvent(NetEntity target) : EntityEventArgs
{
    public readonly NetEntity Target = target;
}
