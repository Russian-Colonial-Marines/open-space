using Content.Shared.CartridgeLoader;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.NanoGallery;

[Serializable, NetSerializable]
public sealed class NanoGalleryUiState(List<PdaMediaEntry> entries) : BoundUserInterfaceState
{
    public readonly List<PdaMediaEntry> Entries = entries;
}

[Serializable, NetSerializable]
public sealed class NanoGalleryEditMessage(Guid imageId, string? title) : CartridgeMessageEvent
{
    public readonly Guid ImageId = imageId;
    public readonly string? Title = title;
}
