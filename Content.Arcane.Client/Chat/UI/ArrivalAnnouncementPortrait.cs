using Content.Arcane.Common.Preferences;
using Content.Client.Lobby.UI.ProfileEditorControls;
using Content.Goobstation.UIKit.UserInterface.Controls;
using Content.Shared.Chat;
using Content.Shared.Preferences;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Chat.UI;

/// <summary>
/// Shows a station arrival from its public appearance snapshot instead of relying on PVS.
/// Creates the preview only while the card is visible.
/// </summary>
internal sealed class ArrivalAnnouncementPortrait : PanelContainer
{
    private readonly ArrivalPortraitSnapshot _portrait;
    private readonly IPrototypeManager _prototypes = IoCManager.Resolve<IPrototypeManager>();
    private readonly ProfilePreviewSpriteView _preview;
    private bool _loaded;

    public ArrivalAnnouncementPortrait(ArrivalPortraitSnapshot portrait, Color accent, bool frameIcon)
    {
        _portrait = portrait;
        MouseFilter = MouseFilterMode.Ignore;
        RectClipContent = true;
        PanelOverride = new StyleBoxFlat
        {
            BackgroundColor = frameIcon ? AnnouncementCardStyle.IconBackground(accent) : Color.Transparent,
            BorderColor = frameIcon ? AnnouncementCardStyle.IconBorder(accent) : Color.Transparent,
            BorderThickness = new Thickness(1),
        };
        _preview = new ProfilePreviewSpriteView
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MouseFilter = MouseFilterMode.Ignore,
            OverrideDirection = Direction.South,
            Stretch = SpriteView.StretchMode.Fill,
            Margin = new Thickness(7),
        };
        AddChild(_preview);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_loaded || !VisibleInTree)
            return;

        _loaded = true;
        if (!_prototypes.TryIndex(_portrait.Species, out _) || !_prototypes.TryIndex(_portrait.Job, out var job))
            return;

        // Only a local preview profile is constructed; no private preferences or loadouts are transmitted.
        var profile = HumanoidCharacterProfile.DefaultWithSpecies(_portrait.Species, _portrait.Sex)
            .WithCharacterAppearance(_portrait.Appearance);
        var customization = new CharacterCustomization();
        if (_portrait.HairGradient is { } gradient)
        {
            customization.HairGradientEnabled = true;
            // Avoid collection expressions: CollectionsMarshal.SetCount is forbidden in the client sandbox.
            customization.HairGradientColors = new List<Color> { gradient.RootColor, gradient.TipColor };
            customization.HairGradientStyle = gradient.Style;
            customization.HairGradientOffset = gradient.Offset;
        }

        if (_portrait.WingTipColor is { } tips)
        {
            customization.WingTipsEnabled = true;
            customization.WingTipColor = tips;
        }

        _preview.LoadPreview(profile.WithCustomization(customization), job);
    }

    protected override void VisibilityChanged(bool newVisible)
    {
        base.VisibilityChanged(newVisible);
        if (!newVisible && _loaded)
        {
            _preview.ClearPreview();
            _loaded = false;
        }
    }

    protected override void ExitedTree()
    {
        _loaded = false;
        base.ExitedTree();
    }
}
