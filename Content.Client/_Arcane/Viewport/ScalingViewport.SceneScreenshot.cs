using System.Numerics;
using Content.Client.Outline;
using Robust.Client.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client.Viewport;

public sealed partial class ScalingViewport
{
    private readonly List<Action<Image<Rgba32>, Matrix3x2>> _sceneScreenshots = new();

    /// <summary>
    /// Queue a world-only photograph with the same eye, lighting and FOV as this viewport.
    /// The callback also receives the world-to-image transform of the rendered frame.
    /// </summary>
    public void ScreenshotScene(Action<Image<Rgba32>, Matrix3x2> callback)
        => _sceneScreenshots.Add(callback);

    private void CaptureQueuedScenes(IClydeViewport world)
    {
        if (_sceneScreenshots.Count == 0 || world.Eye == null)
            return;

        var callbacks = _sceneScreenshots.ToArray();
        _sceneScreenshots.Clear();

        using var photograph = _clyde.CreateViewport(world.Size, name: "scene-photograph");
        photograph.Eye = world.Eye;
        photograph.RenderScale = world.RenderScale;
        photograph.ClearColor = world.ClearColor;
        photograph.AutomaticRender = false;
        photograph.ClearWhenMissingEye = world.ClearWhenMissingEye;

        var worldToImage = photograph.GetWorldToLocalMatrix();
        var outlines = _entityManager.System<InteractionOutlineSystem>();
        SceneScreenshotPass.Render(photograph, outlines);
        photograph.RenderTarget.CopyPixelsToMemory<Rgba32>(image =>
        {
            using (image)
            {
                foreach (var callback in callbacks)
                    callback(image, worldToImage);
            }
        });
    }
}

/// <summary>
/// Identifies only the separate photograph viewport while its world is being drawn.
/// </summary>
internal static class SceneScreenshotPass
{
    private static IClydeViewport? _viewport;

    public static bool SuppressHud(IClydeViewport viewport)
        => ReferenceEquals(_viewport, viewport);

    public static void Render(IClydeViewport viewport, InteractionOutlineSystem outlines)
    {
        var previous = _viewport;
        _viewport = viewport;
        try
        {
            outlines.RenderWithoutInteractionOutline(viewport.Render);
        }
        finally
        {
            _viewport = previous;
        }
    }
}
