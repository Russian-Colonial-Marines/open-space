using Content.Arcane.Shared.NanoGallery;

namespace Content.Arcane.Server.NanoGallery;

[RegisterComponent, Access(typeof(NanoGallerySystem))]
public sealed partial class NanoGalleryCartridgeComponent : Component
{
    public readonly List<PdaMediaEntry> Entries = new();
    public TimeSpan NextSave;
}

/// <summary>
/// Optional local image provider for media components added by other features.
/// </summary>
[ByRefEvent]
public record struct NanoGalleryExtractImageEvent(PdaMediaImage? Image = null,
    PdaMediaSourceKind Kind = PdaMediaSourceKind.Photo, string? Title = null);
