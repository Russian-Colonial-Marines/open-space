using System.Numerics;
using Robust.Client.GameObjects;

namespace Content.Client.Clickable;

public sealed partial class ClickableSystem
{
    /// <summary>
    /// Invert the layer's rendering strategy before testing its click map. Facade layers can face the camera
    /// while other layers on the same entity retain their native rotation.
    /// </summary>
    private static Vector2 GetLayerClickPosition(SpriteComponent sprite, SpriteComponent.Layer layer,
        Vector2 worldPosition, Vector2 spritePosition, Angle worldRotation, Angle eyeRotation, Angle relativeRotation,
        Matrix3x2 inverseSpriteMatrix, Vector2 spriteLocalPosition)
    {
        if (!sprite.GranularLayersRendering || layer.RenderingStrategy == LayerRenderingStrategy.UseSpriteStrategy)
            return spriteLocalPosition;

        var rotation = layer.RenderingStrategy switch
        {
            LayerRenderingStrategy.Default => worldRotation,
            LayerRenderingStrategy.NoRotation => -eyeRotation,
            LayerRenderingStrategy.SnapToCardinals => worldRotation - relativeRotation.RoundToCardinalAngle(),
            _ => throw new NotSupportedException($"Unsupported layer rendering strategy: {layer.RenderingStrategy}."),
        };
        var inverseEntityMatrix = Matrix3Helpers.CreateInverseTransform(spritePosition, rotation);
        return Vector2.Transform(Vector2.Transform(worldPosition, inverseEntityMatrix), inverseSpriteMatrix);
    }
}
