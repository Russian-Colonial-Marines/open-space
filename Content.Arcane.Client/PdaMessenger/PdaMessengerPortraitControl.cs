using Content.Arcane.Common.Preferences;
using Content.Client.Lobby.UI.ProfileEditorControls;
using Content.Shared.Chat;
using Content.Shared.Clothing;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Roles;
using Content.Trauma.Common.Inventory;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.PdaMessenger;

/// <summary>
/// Renders a waist-up public character portrait without consulting the local user's loadouts or the target's entity.
/// </summary>
internal sealed class PdaMessengerPortraitControl : Control
{
    private static readonly ProtoId<InventorySlotPrototype> JumpsuitSlot = "jumpsuit";
    private readonly IPrototypeManager _prototypes = IoCManager.Resolve<IPrototypeManager>();
    private readonly IEntityManager _entities = IoCManager.Resolve<IEntityManager>();
    private readonly Func<bool> _tryReserveLoad;
    private readonly ProfilePreviewSpriteView _preview;
    private readonly Label _initials;
    private ArrivalPortraitSnapshot? _portrait;
    private bool _loaded;

    public PdaMessengerPortraitControl(int size, Func<bool> tryReserveLoad)
    {
        _tryReserveLoad = tryReserveLoad;
        MouseFilter = MouseFilterMode.Ignore;
        RectClipContent = true;
        MinSize = new Vector2(size);
        MaxSize = new Vector2(size);
        _initials = new Label
        {
            Align = Label.AlignMode.Center,
            VAlign = Label.VAlignMode.Center,
            MinSize = new Vector2(size),
            MouseFilter = MouseFilterMode.Ignore,
        };
        AddChild(_initials);
        _preview = new ProfilePreviewSpriteView
        {
            MinSize = new Vector2(size * 2f),
            MaxSize = new Vector2(size * 2f),
            Scale = new Vector2(size / 15f),
            MouseFilter = MouseFilterMode.Ignore,
            OverrideDirection = Direction.South,
            // Some equipped layers have oversized transparent sprite bounds. Fit to the
            // humanoid texture scale, not those bounds, so every uniform is cropped at the waist.
            Stretch = SpriteView.StretchMode.None,
            Visible = false,
        };
        AddChild(_preview);
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        _initials.Measure(MinSize);
        _preview.Measure(MinSize * 2f);
        return MinSize;
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        _initials.Arrange(UIBox2.FromDimensions(Vector2.Zero, finalSize));
        // Place the oversized sprite explicitly. LayoutContainer's positional margins account for
        // the preview's alignment as well, which can shift it by another half of the frame.
        var position = finalSize * new Vector2(-0.5f, -0.04f);
        _preview.Arrange(UIBox2.FromDimensions(position, finalSize * 2f));
        return finalSize;
    }

    /// <summary>
    /// Updates the public snapshot and initials. Unchanged snapshots retain a live preview while visible.
    /// </summary>
    public void SetPortrait(ArrivalPortraitSnapshot? portrait, string name)
    {
        var initials = string.Empty;
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words)
        {
            initials += char.IsSurrogatePair(word, 0) ? word[..2] : word[..1];
            if (initials.Length >= 2)
                break;
        }

        _initials.Text = initials.Length == 0 ? "?" : initials.ToUpperInvariant();
        if (Equals(_portrait, portrait))
            return;

        _portrait = portrait;
        ClearPortrait();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (!VisibleInTree || !IntersectsClip())
        {
            ClearPortrait();
            return;
        }

        if (_loaded || _portrait == null || !_tryReserveLoad())
            return;

        _loaded = true;
        if (!_prototypes.TryIndex(_portrait.Species, out _) || !_prototypes.TryIndex(_portrait.Job, out var job))
            return;

        var profile = HumanoidCharacterProfile.DefaultWithSpecies(_portrait.Species, _portrait.Sex)
            .WithCharacterAppearance(_portrait.Appearance);
        if (_portrait.HairGradient is { } gradient)
        {
            profile = profile.WithCustomization(new CharacterCustomization
            {
                HairGradientEnabled = true,
                HairGradientColors = new List<Color> { gradient.RootColor, gradient.TipColor },
                HairGradientStyle = gradient.Style,
                HairGradientOffset = gradient.Offset,
            });
        }

        // The clothed preview path applies the viewing player's role loadout.
        // Use the stock uniform on a bare dummy, never the active character or player preferences.
        _preview.LoadPreview(profile, showClothes: false, showUnderwear: false);
        EquipStockUniform(_preview.PreviewDummy, job, profile);
        _preview.Visible = true;
        _initials.Visible = false;
    }

    private bool IntersectsClip()
    {
        var visible = GlobalPixelRect;
        if (visible.Right <= visible.Left || visible.Bottom <= visible.Top)
            return false;

        // FrameUpdate visits every logically visible row, even outside the ScrollContainer's clip.
        for (var ancestor = Parent; ancestor != null; ancestor = ancestor.Parent)
        {
            if ((ancestor.RectClipContent || ancestor.Parent == null) &&
                !IntersectClip(ref visible, ancestor.GlobalPixelRect))
                return false;
        }

        return true;
    }

    internal static bool IntersectClip(ref UIBox2i visible, UIBox2i ancestor)
    {
        var left = Math.Max(visible.Left, ancestor.Left);
        var top = Math.Max(visible.Top, ancestor.Top);
        var right = Math.Min(visible.Right, ancestor.Right);
        var bottom = Math.Min(visible.Bottom, ancestor.Bottom);
        if (right <= left || bottom <= top)
            return false;

        visible = new UIBox2i(left, top, right, bottom);
        return true;
    }

    private void EquipStockUniform(EntityUid dummy, JobPrototype job, HumanoidCharacterProfile profile)
    {
        var inventory = _entities.System<InventorySystem>();
        _prototypes.Resolve(job.StartingGear, out var gear);
        if (!inventory.TryGetSlots(dummy, out var slots))
            return;

        foreach (var slot in slots)
        {
            var prototype = slot.Name == JumpsuitSlot
                ? StockJumpsuit(_prototypes, job, profile)
                : ((IEquipmentLoadout?) gear)?.GetGear(slot.Name);
            if (string.IsNullOrEmpty(prototype))
                continue;

            var item = _entities.Spawn(prototype, MapCoordinates.Nullspace);
            if (!inventory.TryEquip(dummy, item, slot.Name, silent: true, force: true))
                _entities.DeleteEntity(item);
        }
    }

    /// <summary>
    /// Fixed uniforms win. Many jobs, including Captain, define their uniform only in the
    /// job defaults. Use the same selection as a fresh spawn, without a player session,
    /// saved choices or any of the other configurable slots.
    /// </summary>
    internal static string StockJumpsuit(IPrototypeManager prototypes, JobPrototype job, HumanoidCharacterProfile profile)
    {
        if (prototypes.Resolve(job.StartingGear, out var fixedGear) &&
            ((IEquipmentLoadout) fixedGear).GetGear(JumpsuitSlot) is { Length: > 0 } uniform)
            return uniform;

        var role = LoadoutSystem.GetJobPrototype(job.ID);
        if (!prototypes.HasIndex<RoleLoadoutPrototype>(role))
            return string.Empty;

        var defaults = new RoleLoadout(role);
        defaults.SetDefault(profile, null, prototypes);
        foreach (var choices in defaults.SelectedLoadouts.Values)
        {
            foreach (var choice in choices)
            {
                if (!prototypes.TryIndex(choice.Prototype, out var preset))
                    continue;

                IEquipmentLoadout equipment = prototypes.Resolve(preset.StartingGear, out var gear) ? gear : preset;
                if (equipment.GetGear(JumpsuitSlot) is { Length: > 0 } jumpsuit)
                    return jumpsuit;
            }
        }

        return string.Empty;
    }

    protected override void VisibilityChanged(bool newVisible)
    {
        base.VisibilityChanged(newVisible);
        if (!newVisible)
            ClearPortrait();
    }

    protected override void ExitedTree()
    {
        ClearPortrait();
        base.ExitedTree();
    }

    private void ClearPortrait()
    {
        if (!_loaded)
            return;

        _loaded = false;
        _preview.ClearPreview();
        _preview.Visible = false;
        _initials.Visible = true;
    }
}
