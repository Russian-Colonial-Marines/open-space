using Content.Client.Graphics;
using Robust.Client.GameObjects;

namespace Content.Client.Outline;

public sealed partial class InteractionOutlineSystem
{
    internal void RenderWithoutInteractionOutline(Action render)
    {
        if (_lastHoveredEntity is not { } entity ||
            !TryComp(entity, out SpriteComponent? sprite) ||
            !_sprite.TryGetPostShader(sprite, ContentPostShaderIds.InteractionOutline, out var outline))
        {
            render();
            return;
        }

        // Preserve the actual shader and its ordering constraints without touching other sprite effects.
        var restore = new SpriteComponent.PostShaderArgs(outline.Id, outline.Shader)
        {
            Before = outline.Before,
            After = outline.After,
            GetScreenTexture = outline.GetScreenTexture,
            RaiseShaderEvent = outline.RaiseShaderEvent,
        };

        _sprite.RemovePostShader(sprite, outline.Id);
        try
        {
            render();
        }
        finally
        {
            if (_enabled && _cvarEnabled && _lastHoveredEntity == entity &&
                TryComp(entity, out SpriteComponent? current) && ReferenceEquals(sprite, current) &&
                !_sprite.HasPostShader(sprite, outline.Id))
                _sprite.SetPostShader(sprite, restore);
        }
    }
}
