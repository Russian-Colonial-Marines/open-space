namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private readonly SendGlyph _sendGlyph = new();

    private sealed class SendGlyph : Control
    {
        private static readonly Vector2[] Outline =
        {
            new(-8, -6), new(8, 0), new(-8, 6), new(-5, 0), new(-8, -6),
        };

        public Color Ink { get; set; } = Color.White;

        public SendGlyph()
        {
            MinSize = new Vector2(18);
            HorizontalAlignment = HAlignment.Center;
            VerticalAlignment = VAlignment.Center;
            MouseFilter = MouseFilterMode.Ignore;
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            var center = (Vector2) PixelSize / 2f;
            for (var i = 1; i < Outline.Length; i++)
                handle.DrawLine(center + Outline[i - 1] * UIScale, center + Outline[i] * UIScale, Ink);
            handle.DrawLine(center + new Vector2(-5, 0) * UIScale, center + new Vector2(3, 0) * UIScale, Ink);
        }
    }
}
