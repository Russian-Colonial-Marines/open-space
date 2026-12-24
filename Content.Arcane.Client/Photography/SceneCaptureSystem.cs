using System.IO;
using Content.Arcane.Shared.Photography;
using Content.Client.Viewport;
using Robust.Client.State;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Content.Arcane.Client.Photography;

/// <summary>
/// Samples a separate world render with the photographer's eye and without transient HUD.
/// </summary>
public sealed partial class SceneCaptureSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IEyeManager _eyes = default!;
    [Dependency] private IStateManager _states = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ScenePhotoVisibilitySystem _visibility = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<SceneCaptureRequest>(OnCaptureRequested);
    }

    private void OnCaptureRequested(SceneCaptureRequest request)
    {
        if (_states.CurrentState is not IMainViewportState state ||
            !TryGetEntity(request.Center.NetEntity, out _))
            return;

        var viewport = state.Viewport.Viewport;
        var center = _transform.ToMapCoordinates(GetCoordinates(request.Center));
        if (viewport.RenderPaused || _eyes.CurrentMap != center.MapId)
            return;

        viewport.ScreenshotScene((frame, worldToImage) =>
        {
            if (_states.CurrentState != state || _eyes.CurrentMap != center.MapId || viewport.Parent == null ||
                !_visibility.CanPhotographScene(center))
                return;

            var middle = Vector2.Transform(center.Position, worldToImage);
            if (!float.IsFinite(middle.X) || !float.IsFinite(middle.Y) ||
                middle.X < 0 || middle.Y < 0 || middle.X >= frame.Width || middle.Y >= frame.Height)
                return;

            var worldScale = Vector2.TransformNormal(Vector2.UnitX, worldToImage).Length();
            if (!float.IsFinite(worldScale) || worldScale <= 0f)
                return;

            _net.ClientSendMessage(new ScenePhotoUploadMessage
            {
                Ticket = request.Ticket,
                Pixels = Sample(frame, middle, worldScale),
            });
        });
    }

    /// <summary>
    /// Samples a three-tile square from image-space pixels into a 96 × 96 row-major RGB frame.
    /// The caller supplies a finite center and positive pixels per tile; samples outside the frame remain black.
    /// </summary>
    public static byte[] Sample(Image<Rgba32> frame, Vector2 center, float pixelsPerTile)
    {
        var result = new byte[ScenePhotoRules.PixelBytes];
        var side = ScenePhotoRules.Side;
        var span = ScenePhotoRules.WorldSide * pixelsPerTile;
        var corner = center - new Vector2(span / 2f);
        var left = Math.Clamp((int) MathF.Floor(corner.X), 0, frame.Width);
        var top = Math.Clamp((int) MathF.Floor(corner.Y), 0, frame.Height);
        var right = Math.Clamp((int) MathF.Ceiling(corner.X + span), left, frame.Width);
        var bottom = Math.Clamp((int) MathF.Ceiling(corner.Y + span), top, frame.Height);
        if (right == left || bottom == top)
            return result;

        // Content may crop a render-target image and encode it in memory, but the
        // engine sandbox does not expose direct client reads of ImageSharp pixels.
        // Encode only the crop, never the entire viewport.
        using var crop = frame.Clone(ctx => ctx.Crop(new Rectangle(left, top, right - left, bottom - top)));
        using var stream = new MemoryStream();
        crop.SaveAsBmp(stream);
        var bmp = stream.ToArray();
        if (bmp.Length < 54 || bmp[0] != (byte) 'B' || bmp[1] != (byte) 'M')
            return result;

        var offset = ReadBmpInt(bmp, 10);
        var signedHeight = ReadBmpInt(bmp, 22);
        var bytes = (bmp[28] | bmp[29] << 8) / 8;
        var width = right - left;
        var height = bottom - top;
        if (bytes is not (3 or 4) || offset < 54 || (signedHeight != height && signedHeight != -height))
            return result;

        var stride = (width * bytes + 3) & ~3;
        if (offset > bmp.Length - stride * height)
            return result;

        for (var y = 0; y < side; y++)
        {
            var sy = (int) MathF.Floor(corner.Y + (y + 0.5f) * span / side) - top;
            if (sy < 0 || sy >= height)
                continue;

            var row = offset + (signedHeight > 0 ? height - 1 - sy : sy) * stride;
            for (var x = 0; x < side; x++)
            {
                var sx = (int) MathF.Floor(corner.X + (x + 0.5f) * span / side) - left;
                if (sx < 0 || sx >= width)
                    continue;

                var src = row + sx * bytes;
                var dst = (x + y * side) * 3;
                result[dst] = bmp[src + 2];
                result[dst + 1] = bmp[src + 1];
                result[dst + 2] = bmp[src];
            }
        }

        return result;
    }

    private static int ReadBmpInt(byte[] bytes, int start)
        => bytes[start] | bytes[start + 1] << 8 | bytes[start + 2] << 16 | bytes[start + 3] << 24;
}
