// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Implants;

[Serializable, NetSerializable]
public sealed class ExileWarningEvent(NetEntity anchor, ExileWarningKind kind) : EntityEventArgs
{
    public readonly NetEntity Anchor = anchor;
    public readonly ExileWarningKind Kind = kind;
}

[Serializable, NetSerializable]
public enum ExileWarningKind : byte
{
    ShuttleConsole,
    StationGateway,
}
