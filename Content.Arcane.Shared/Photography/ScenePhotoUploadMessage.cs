using Lidgren.Network;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Photography;

/// <summary>
/// A fixed-size upload. The synchronous server handler reads pixels only for an accepted shutter ticket.
/// </summary>
public sealed class ScenePhotoUploadMessage : NetMessage
{
    private NetIncomingMessage? _incoming;

    public override MsgGroups MsgGroup => MsgGroups.EntityEvent;
    public uint Ticket;
    public byte[]? Pixels;
    public bool HasPayload => _incoming != null;

    public static bool IsValidWireLength(long remainingBits)
        => remainingBits == (ScenePhotoRules.PixelBytes + sizeof(uint)) * 8;

    public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
    {
        // Reject size mismatches before any image allocation. There is no client-supplied array length.
        if (!IsValidWireLength(buffer.LengthBits - buffer.Position))
            return;

        Ticket = buffer.ReadUInt32();
        _incoming = buffer;
    }

    /// <summary>
    /// Call once, before the network receive callback returns and its buffer is recycled.
    /// </summary>
    public byte[]? TakePixels()
    {
        var incoming = _incoming;
        _incoming = null;
        return incoming?.ReadBytes(ScenePhotoRules.PixelBytes);
    }

    public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
    {
        if (Pixels is not { Length: ScenePhotoRules.PixelBytes } bytes)
            throw new InvalidOperationException("Invalid photograph payload size.");

        buffer.Write(Ticket);
        buffer.Write(bytes);
    }
}
