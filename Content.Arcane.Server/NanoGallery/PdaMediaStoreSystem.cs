using Content.Arcane.Shared.NanoGallery;
using Content.Shared.CartridgeLoader;
using Content.Shared.GameTicking;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.NanoGallery;

/// <summary>
/// Round-local bounded original images shared by gallery entries and chat messages.
/// </summary>
public sealed partial class PdaMediaStoreSystem : EntitySystem
{
    private const int MaxImages = 1024;
    private static readonly TimeSpan FetchInterval = TimeSpan.FromMilliseconds(85);
    private static readonly TimeSpan CompactionInterval = TimeSpan.FromSeconds(3);
    private TimeSpan _nextCompaction;
    private readonly Dictionary<Guid, (PdaMediaEntry Entry, PdaMediaImage Image)> _images = new();
    private readonly Dictionary<EntityUid, TimeSpan> _nextFetch = new();
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnCleanup);
    }

    private void OnCleanup(RoundRestartCleanupEvent args)
    {
        _images.Clear();
        _nextFetch.Clear();
        _nextCompaction = TimeSpan.Zero;
    }

    public PdaMediaEntry? Store(string title, PdaMediaSourceKind kind, PdaMediaImage image)
    {
        if (!image.IsValid())
            return null;

        if (_images.Count >= MaxImages)
        {
            CompactAtCapacity();
            if (_images.Count >= MaxImages)
                return null;
        }

        var entry = new PdaMediaEntry(Guid.NewGuid(), title, kind, image.Width, image.Height, _timing.CurTime);
        _images.Add(entry.ImageId, (entry, image with
        {
            Palette = image.Palette == null ? null : (Color[]) image.Palette.Clone(),
            Pixels = (byte[]) image.Pixels.Clone(),
        }));
        return entry;
    }

    private void CompactAtCapacity()
    {
        if (_timing.RealTime < _nextCompaction)
            return;

        _nextCompaction = _timing.RealTime + CompactionInterval;
        var query = new PdaMediaRetentionQueryEvent(new HashSet<Guid>(_images.Keys));
        RaiseLocalEvent(ref query);
        foreach (var unreferenced in query.Candidates)
            _images.Remove(unreferenced);
    }

    public PdaMediaEntry? GetEntry(Guid imageId)
        => _images.TryGetValue(imageId, out var stored) ? stored.Entry : null;

    /// <summary>
    /// Replies only to the requesting BUI actor; the calling cartridge checks media ownership.
    /// </summary>
    public void SendImage(EntityUid loader, EntityUid actor, Guid imageId)
    {
        if (!_images.TryGetValue(imageId, out var stored) ||
            !TryComp<CartridgeLoaderComponent>(loader, out var cartridge) ||
            !_ui.IsUiOpen(loader, cartridge.UiKey, actor) ||
            (_nextFetch.TryGetValue(actor, out var next) && _timing.RealTime < next))
        {
            return;
        }

        _nextFetch[actor] = _timing.RealTime + FetchInterval;
        _ui.ServerSendUiMessage(loader, cartridge.UiKey, new PdaMediaImageMessage(imageId, stored.Image), actor);
    }
}
