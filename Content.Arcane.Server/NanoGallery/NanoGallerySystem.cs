using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.Paint;
using Content.Shared.CartridgeLoader;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.GameTicking;
using Content.Shared.Interaction;
using Content.Shared.PDA;
using Content.Shared.Popups;
using Content.Trauma.Common.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.NanoGallery;

public sealed partial class NanoGallerySystem : EntitySystem
{
    public const int MaxEntries = 20;
    private const int MaxTitleLength = 64;
    private static readonly TimeSpan SaveCooldown = TimeSpan.FromSeconds(5);
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private CartridgeLoaderSystem _cartridges = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private PdaMediaStoreSystem _media = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    private DateTime _stationDate;

    public override void Initialize()
    {
        base.Initialize();

        // The base PDA publishes its date only after the UI has been opened.
        // Match its station calendar for captures made before the first open.
        Subs.CVar(_config, TraumaCVars.YearOffset, years => _stationDate = DateTime.Today.AddYears(years), true);
        SubscribeLocalEvent<PdaMediaRetentionQueryEvent>(OnRetainMedia);
        SubscribeLocalEvent<NanoGalleryCartridgeComponent, CartridgeUiReadyEvent>(OnReady);
        SubscribeLocalEvent<NanoGalleryCartridgeComponent, CartridgeRelayedEvent<AfterInteractEvent>>(OnUse);
        SubscribeLocalEvent<NanoGalleryCartridgeComponent, CartridgeMessageEvent>(OnMessage);
    }

    private void OnRetainMedia(ref PdaMediaRetentionQueryEvent query)
    {
        var galleries = AllEntityQuery<NanoGalleryCartridgeComponent>();
        while (query.HasCandidates && galleries.MoveNext(out _, out var gallery))
        {
            foreach (var entry in gallery.Entries)
                query.Retain(entry.ImageId);
        }
    }

    private Entity<NanoGalleryCartridgeComponent>? GetGallery(EntityUid loader)
    {
        if (TryComp<CartridgeLoaderComponent>(loader, out var device) && device.ActiveProgram is { } active &&
            TryComp<NanoGalleryCartridgeComponent>(active, out var gallery))
            return (active, gallery);

        if (_slots.GetItemOrNull(loader, CartridgeLoaderComponent.CartridgeSlotId) is { } inserted &&
            TryComp<NanoGalleryCartridgeComponent>(inserted, out var insertedGallery))
            return (inserted, insertedGallery);

        return _cartridges.TryGetProgram<NanoGalleryCartridgeComponent>(loader);
    }

    public List<PdaMediaEntry> GetEntries(EntityUid loader)
        => GetGallery(loader) is { } cart
            ? new List<PdaMediaEntry>(cart.Comp.Entries)
            : new List<PdaMediaEntry>();

    public bool Contains(EntityUid loader, Guid imageId)
        => GetGallery(loader) is { } cart &&
            cart.Comp.Entries.Exists(entry => entry.ImageId == imageId);

    /// <summary>
    /// Copies an image the calling chat cartridge has already authorized.
    /// </summary>
    public bool SaveFromChat(EntityUid loader, EntityUid actor, Guid imageId)
    {
        if (GetGallery(loader) is not { } cart ||
            _media.GetEntry(imageId) is not { } entry ||
            cart.Comp.Entries.Exists(candidate => candidate.ImageId == imageId) ||
            !CanSave(cart.Comp, actor))
            return false;

        Save(cart.Comp, loader, actor, entry);
        return true;
    }

    private bool CanSave(NanoGalleryCartridgeComponent cart, EntityUid actor)
    {
        if (_timing.CurTime < cart.NextSave)
        {
            _popup.PopupCursor(Loc.GetString("nano-gallery-cooldown",
                ("seconds", (int) Math.Ceiling((cart.NextSave - _timing.CurTime).TotalSeconds))), actor);
            return false;
        }

        if (cart.Entries.Count < MaxEntries)
            return true;

        _popup.PopupCursor(Loc.GetString("nano-gallery-full"), actor);
        return false;
    }

    private void Save(NanoGalleryCartridgeComponent cart, EntityUid loader, EntityUid actor, PdaMediaEntry entry)
    {
        // Keep the PDA's station calendar at addition, not whatever date is current when the image is viewed.
        var date = TryComp<PdaComponent>(loader, out var pda) && pda.CurrentDate != default
            ? pda.CurrentDate.Date
            : _stationDate;
        var elapsed = _timing.CurTime - _ticker.RoundStartTimeSpan;
        cart.Entries.Add(entry with { SavedAt = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed, SavedOn = date });
        cart.NextSave = _timing.CurTime + SaveCooldown;
        _popup.PopupCursor(Loc.GetString("nano-gallery-saved"), actor);
    }

    private void OnUse(Entity<NanoGalleryCartridgeComponent> cart, ref CartridgeRelayedEvent<AfterInteractEvent> args)
    {
        if (args.Args.Handled || !args.Args.CanReach || args.Args.Target is not { } target ||
            GetGallery(args.Loader.Owner)?.Owner != cart.Owner)
            return;

        var capture = new NanoGalleryExtractImageEvent();
        if (TryComp<PaintSurfaceComponent>(target, out var surface) && surface.Image is { } paint)
            capture = new NanoGalleryExtractImageEvent(PdaMediaImage.FromPaint(paint), PdaMediaSourceKind.Canvas, surface.Title);
        else
            RaiseLocalEvent(target, ref capture);

        if (capture.Image is not { } image || !image.IsValid())
            return;

        var actor = args.Args.User;
        args.Args.Handled = true;
        if (!CanSave(cart.Comp, actor))
            return;

        if (_media.Store(NormalizeTitle(capture.Title) ?? string.Empty, capture.Kind, image) is not { } entry)
        {
            _popup.PopupCursor(Loc.GetString("nano-gallery-store-full"), actor);
            return;
        }

        Save(cart.Comp, args.Loader.Owner, actor, entry);
        if (args.Loader.Comp.ActiveProgram == cart.Owner)
            UpdateUi(cart.Comp, args.Loader.Owner);
        else
        {
            var captured = new NanoGalleryBackgroundCaptureEvent();
            RaiseLocalEvent(args.Loader.Owner, ref captured);
        }
    }

    private void OnReady(Entity<NanoGalleryCartridgeComponent> cart, ref CartridgeUiReadyEvent args)
        => UpdateUi(cart.Comp, args.Loader.Owner);

    private void OnMessage(Entity<NanoGalleryCartridgeComponent> cart, ref CartridgeMessageEvent args)
    {
        var loader = GetEntity(args.LoaderUid);
        if (args is PdaMediaImageRequest request && cart.Comp.Entries.Exists(e => e.ImageId == request.ImageId))
            _media.SendImage(loader, args.Actor, request.ImageId);
        else if (args is NanoGalleryEditMessage edit)
        {
            var index = cart.Comp.Entries.FindIndex(e => e.ImageId == edit.ImageId);
            if (index < 0)
                return;

            if (edit.Title == null)
                cart.Comp.Entries.RemoveAt(index);
            else if (NormalizeTitle(edit.Title) is { } title)
                cart.Comp.Entries[index] = cart.Comp.Entries[index] with { Title = title };
            else
                return;

            UpdateUi(cart.Comp, loader);
        }
    }

    internal static string? NormalizeTitle(string? title)
    {
        if (title == null || title.Length > MaxTitleLength)
            return null;

        foreach (var character in title)
        {
            if (char.IsControl(character))
                return null;
        }

        var trimmed = title.Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    private void UpdateUi(NanoGalleryCartridgeComponent cart, EntityUid loader)
        => _cartridges.UpdateCartridgeUiState(loader, new NanoGalleryUiState(new List<PdaMediaEntry>(cart.Entries)));
}

[ByRefEvent]
internal readonly record struct NanoGalleryBackgroundCaptureEvent;
