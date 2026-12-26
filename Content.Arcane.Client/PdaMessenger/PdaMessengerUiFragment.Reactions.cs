using System.Globalization;
using System.Linq;
using Content.Arcane.Shared.PdaMessenger;
using Content.Client.Stylesheets;
using Robust.Client.ResourceManagement;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    // Indexed by the existing reaction IDs; reuse emote-wheel art without playing the emotes.
    // The ink rectangles exclude existing transparent margins so the same sprites center at every UI scale.
    private static readonly (string Path, UIBox2 Ink)[] ReactionArt =
    [
        ("/Textures/Interface/Emotes/clap.png", new UIBox2(1, 4, 25, 25)),
        ("/Textures/_Arcane/Interface/heartIcon.png", new UIBox2(2, 2, 18, 18)), // Open-Space-Edit: ErpPanel/heart_icon.png (1, 0, 32, 32) > heartIcon.png (2, 2, 18, 18)
        ("/Textures/Interface/Emotes/laugh.png", new UIBox2(5, 4, 27, 26)),
        ("/Textures/_Goobstation/Interface/Emotes/scream.png", new UIBox2(4, 4, 28, 26)),
        ("/Textures/Interface/Emotes/cry.png", new UIBox2(5, 4, 27, 26)),
        ("/Textures/Interface/Emotes/sigh.png", new UIBox2(5, 4, 27, 26)),
    ];

    private static ContainerButton ReactionChoice(byte reaction, Action select)
    {
        var button = new ContainerButton
        {
            Name = "NanoMaxReactionChoice-" + reaction,
            MinSize = new Vector2(26),
            ToolTip = T("reaction-" + reaction),
            StyleClasses = { ContainerButton.StyleClassButton, StyleClass.ButtonSquare },
        };
        button.AddChild(new ReactionGlyph(reaction, 18));
        button.OnPressed += _ => select();
        return button;
    }

    private Control BuildReactionLine(IEnumerable<byte> reactions)
    {
        var row = new WrapContainer
        {
            LayoutAxis = Axis.Horizontal,
            SeparationOverride = 8,
            CrossSeparationOverride = 2,
        };
        foreach (var group in reactions.Where(r => r < PdaMessengerConversation.ReactionCount)
                     .GroupBy(r => r).OrderBy(g => g.Key))
        {
            var chip = new BoxContainer
            {
                Name = "NanoMaxReactionCount-" + group.Key,
                Orientation = LayoutOrientation.Horizontal,
                SeparationOverride = 3,
                MouseFilter = MouseFilterMode.Pass,
                ToolTip = T("reaction-" + group.Key),
            };
            chip.AddChild(new ReactionGlyph(group.Key, 16));
            chip.AddChild(new Label
            {
                Text = group.Count().ToString(CultureInfo.CurrentCulture),
                FontColorOverride = _palette.FgMuted,
                VerticalAlignment = VAlignment.Center,
                MouseFilter = MouseFilterMode.Ignore,
            });
            row.AddChild(chip);
        }
        return row;
    }

    private sealed class ReactionGlyph : Control
    {
        private readonly Texture _texture;
        private readonly UIBox2 _ink;

        public ReactionGlyph(byte reaction, float size)
        {
            var (path, ink) = ReactionArt[reaction];
            _texture = IoCManager.Resolve<IResourceCache>().GetResource<TextureResource>(path);
            _ink = ink;
            MinSize = new Vector2(size);
            HorizontalAlignment = HAlignment.Center;
            VerticalAlignment = VAlignment.Center;
            MouseFilter = MouseFilterMode.Ignore;
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            var scale = Math.Min(PixelSize.X / _ink.Width, PixelSize.Y / _ink.Height);
            var size = _ink.Size * scale;
            handle.DrawTextureRectRegion(_texture, UIBox2.FromDimensions(((Vector2) PixelSize - size) / 2f, size), _ink);
        }
    }
}
