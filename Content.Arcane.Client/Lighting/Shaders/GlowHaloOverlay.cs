using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Arcane.Common.CCVar;
using Content.Client.Graphics;
using Content.Shared.Ghost.Components;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;
using static Robust.Client.GameObjects.SpriteComponent;

namespace Content.Arcane.Client.Lighting.Shaders;

/// <summary>
/// Draws Strong-quality halos with their source sprites, keeping interaction outlines separate.
/// </summary>
public sealed partial class GlowHaloOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = SpriteSystem.UnshadedId;
    private static readonly ProtoId<ShaderPrototype> LightGlowShader = LightingOverlaySystem.LampShader;
    private static readonly ProtoId<ShaderPrototype> UnshadedHaloShader = "UnshadedGlowHalo";
    private static readonly ProtoId<ShaderPrototype> LightHaloShader = "LightGlowHalo";

    private static readonly ProtoId<ShaderPrototype> UnshadedSpriteHaloShader = "UnshadedSpriteHalo";
    private static readonly ProtoId<ShaderPrototype> LightSpriteHaloShader = "LightSpriteHalo";

    private const int HaloMargin = 6;

    /// <summary>
    /// Finding glow sprites means checking every sprite or light around the view, so it isn't done
    /// each frame. Source lifecycle changes update individual entries between scans.
    /// </summary>
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(0.25);
    private static readonly TimeSpan LayerCacheIdleTime = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far around the view to look for sprites, in meters, so that moving doesn't need a scan each frame.
    /// </summary>
    private const float ScanMargin = 6f;

    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IClyde _clyde = default!;

    private readonly SpriteSystem _sprite;
    private readonly SpriteTreeSystem _spriteTree;
    private readonly LightTreeSystem _lightTree;
    private readonly TransformSystem _transform;
    private readonly EntityQuery<MapGridComponent> _gridQuery;
    private readonly EntityQuery<SpriteComponent> _spriteQuery;
    private readonly EntityQuery<GhostComponent> _ghostQuery;

    private readonly ShaderInstance _unshadedHalo;
    private readonly ShaderInstance _lightHalo;
    private readonly ShaderInstance _unshadedSpriteHalo;
    private readonly ShaderInstance _lightSpriteHalo;
    private ShaderInstance? _hoverHalo;
    private readonly HaloDepthPass _hoverLayers;
    private IRenderTexture? _hoverTarget;
    private bool _strong;
    private int _rayCount = 32;
    private float _haloBoost = 1.0f;

    private readonly OverlayResourceCache<ViewportGlow> _viewports = new();
    private readonly HashSet<ViewportGlow> _activeViewports = new();
    private readonly Func<IClydeViewport, ViewportGlow> _createViewportGlow;
    private readonly List<Entity<SpriteComponent, TransformComponent>> _scanned = new();
    private readonly List<Entity<SharedPointLightComponent, TransformComponent>> _lights = new();
    private readonly HaloDepthPass[] _passes;

    // Snap offset of each grid for the viewport being drawn. Every sprite on a grid shares it.
    private readonly Dictionary<EntityUid, Vector2> _gridSnaps = new();

    private readonly Dictionary<HaloKey, ShaderInstance> _active = new();
    private readonly List<ShaderInstance> _lampPool = new();
    private readonly List<ShaderInstance> _glowPool = new();
    private readonly List<(Entity<SpriteComponent> Sprite, int Index, Layer Layer)> _restore = new();
    private readonly Dictionary<Layer, HaloLayerCache> _layers = new();
    private readonly List<Layer> _expiredLayers = new();
    private TimeSpan _nextLayerCachePrune;
    private int _lampsUsed;
    private int _glowsUsed;

    public override OverlaySpace Space => _strong
        ? OverlaySpace.WorldSpaceBelowEntities | OverlaySpace.WorldSpaceBelowFOV
        : OverlaySpace.None;

    public GlowHaloOverlay()
    {
        IoCManager.InjectDependencies(this);
        _createViewportGlow = CreateViewportGlow;
        _sprite = _entities.System<SpriteSystem>();
        _spriteTree = _entities.System<SpriteTreeSystem>();
        _lightTree = _entities.System<LightTreeSystem>();
        _transform = _entities.System<TransformSystem>();
        _gridQuery = _entities.GetEntityQuery<MapGridComponent>();
        _spriteQuery = _entities.GetEntityQuery<SpriteComponent>();
        _ghostQuery = _entities.GetEntityQuery<GhostComponent>();

        _unshadedHalo = _prototypes.Index(UnshadedHaloShader).Instance().Duplicate();
        _lightHalo = _prototypes.Index(LightHaloShader).Instance().Duplicate();
        _unshadedSpriteHalo = _prototypes.Index(UnshadedSpriteHaloShader).Instance().Duplicate();
        _lightSpriteHalo = _prototypes.Index(LightSpriteHaloShader).Instance().Duplicate();
        _hoverLayers = new HaloDepthPass<HoverPass>(this, 0);

        _passes =
        [
            new HaloDepthPass<BelowSprites>(this, int.MinValue),
            new HaloDepthPass<LowFloors>(this, (int) DrawDepth.LowFloors),
            new HaloDepthPass<FloorObjects>(this, (int) DrawDepth.FloorObjects),
            new HaloDepthPass<HighFloorObjects>(this, (int) DrawDepth.HighFloorObjects),
            new HaloDepthPass<Walls>(this, (int) DrawDepth.Walls),
            new HaloDepthPass<WallTops>(this, (int) DrawDepth.WallTops),
            new HaloDepthPass<Objects>(this, (int) DrawDepth.Objects),
            new HaloDepthPass<SmallObjects>(this, (int) DrawDepth.SmallObjects),
            new HaloDepthPass<WallMountedItems>(this, (int) DrawDepth.WallMountedItems),
            new HaloDepthPass<LargeObjects>(this, (int) DrawDepth.LargeObjects),
            new HaloDepthPass<Items>(this, (int) DrawDepth.Items),
            new HaloDepthPass<BelowMobs>(this, (int) DrawDepth.BelowMobs),
            new HaloDepthPass<Mobs>(this, (int) DrawDepth.Mobs),
            new HaloDepthPass<OverMobs>(this, (int) DrawDepth.OverMobs),
            new HaloDepthPass<Doors>(this, (int) DrawDepth.Doors),
            new HaloDepthPass<BlastDoors>(this, (int) DrawDepth.BlastDoors),
            new HaloDepthPass<Overdoors>(this, (int) DrawDepth.Overdoors),
            new HaloDepthPass<Effects>(this, (int) DrawDepth.Effects),
        ];
        foreach (var pass in _passes)
            OverlayManager.AddOverlay(pass);

        _cfg.OnValueChanged(ArcaneCCVars.LightingShaderQuality, OnQualityChanged, true);
        _cfg.OnValueChanged(ArcaneCCVars.LightingHaloSamples, OnHaloSamplesChanged, true);
    }

    private void OnQualityChanged(int quality)
    {
        _strong = quality == LightingOverlaySystem.QualityStrong;
        if (!_strong)
        {
            RestoreLayers();
            _layers.Clear();
        }
    }

    private void OnHaloSamplesChanged(int samples)
    {
        // Приводим к ближайшему допустимому значению: 16, 32 или 64 выборки
        var clamped = samples switch
        {
            <= 24 => 16, // 8 лучей x 2 кольца (резкий лучистый свет, в 9 раз быстрее оригинала)
            <= 48 => 32, // 16 лучей x 2 кольца (сбалансированный, в 4.5 раза быстрее)
            _ => 64,     // 32 луча x 2 кольца (максимум плавности, в 2.25 раза быстрее)
        };

        _rayCount = clamped / 2;
        _haloBoost = clamped switch
        {
            16 => 1.45f, // Компенсация яркости при 16 выборках
            32 => 1.20f, // Компенсация яркости при 32 выборках
            _ => 1.00f,  // Базовая яркость при 64 выборках
        };

        ApplyHaloParams(_unshadedHalo);
        ApplyHaloParams(_lightHalo);
        ApplyHaloParams(_unshadedSpriteHalo);
        ApplyHaloParams(_lightSpriteHalo);

        foreach (var shader in _lampPool)
            ApplyHaloParams(shader);
        foreach (var shader in _glowPool)
            ApplyHaloParams(shader);
    }

    private void ApplyHaloParams(ShaderInstance shader)
    {
        shader.SetParameter("ray_count", _rayCount);
        shader.SetParameter("halo_boost", _haloBoost);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        RestoreLayers();
        if (args.Space != OverlaySpace.WorldSpaceBelowEntities)
            return;

        _active.Clear();
        _lampsUsed = 0;
        _glowsUsed = 0;
        foreach (var pass in _passes)
            pass.Clear();

        if (args.Viewport.Eye is not { } eye)
            return;

        var now = _timing.RealTime;
        PruneLayerCache(now);

        var glow = _viewports.GetForViewport(args.Viewport, _createViewportGlow);
        if (glow.Map != args.MapId
            || now >= glow.NextScan
            || !glow.Bounds.Encloses(args.WorldAABB))
        {
            Scan(glow, args);
        }

        // Apply after the frame's network and appearance updates, independently for each viewport.
        foreach (var uid in glow.Pending)
            RefreshSource(glow, uid);

        glow.Pending.Clear();

        var eyeRotation = eye.Rotation;
        var viewScale = eye.Scale * args.Viewport.RenderScale * new Vector2(EyeManager.PixelsPerMeter, -EyeManager.PixelsPerMeter);
        var viewPosition = eye.Position.Position + eye.Offset;

        _gridSnaps.Clear();
        foreach (var (source, light) in glow.Sprites.Values)
        {
            var (uid, sprite, xform) = source;
            // Keep disabled lamps as candidates so network state changes are visible this frame.
            if (sprite.Deleted || !sprite.Visible || sprite.TreeUid == null || xform.MapID != args.MapId ||
                light is { Deleted: true } or { AddToTree: false })
                continue;

            // Post shaders such as stealth hide the sprite as a whole. Drawn separately, its glow would give it away,
            // so the layer's own draw is all it gets.
            if (HasHidingPostShader(sprite))
                continue;

            var (worldPosition, worldRotation) = _transform.GetWorldPositionRotation(xform);

            // The engine snaps every grid to the screen pixel grid, so follow it to keep the halo aligned
            // with the sprite it surrounds.
            if (xform.GridUid is { } gridUid && _gridQuery.HasComponent(gridUid))
            {
                if (!_gridSnaps.TryGetValue(gridUid, out var snap))
                {
                    var gridPosition = _transform.GetWorldPosition(gridUid);
                    _gridSnaps[gridUid] = snap = PixelSnapOffset(gridPosition, viewPosition, eyeRotation, viewScale, args.Viewport.Size);
                }

                worldPosition += snap;
            }

            var entity = new Entity<SpriteComponent>(uid, sprite);
            var postShaders = _sprite.GetPostShaders(sprite);
            if (_hoverHalo == null && postShaders.Count == 1 && postShaders[0].Shader.Mutable &&
                postShaders[0].Id == ContentPostShaderIds.InteractionOutline &&
                PrepareHoverHalo(entity, postShaders[0].Shader, args, eyeRotation, worldRotation, worldPosition))
            {
                continue;
            }

            if (postShaders.Count == 0 &&
                FitsViewport(args.WorldBounds, _sprite.CalculateBounds(entity, worldPosition, worldRotation, eyeRotation).CalcBoundingBox()))
            {
                PrepareLayers(entity, eyeRotation, worldRotation, now);
                continue;
            }

            // Preserve the established behavior for outline render targets and sources at a viewport boundary.
            CollectLayers(entity, eyeRotation, worldRotation, worldPosition, PassForDepth(sprite.DrawDepth));
        }
    }

    private void RestoreLayers()
    {
        if (_hoverHalo is { } hoverShader)
        {
            hoverShader.SetParameter("arcane_halo_active", false);
            // The renderer binds all sampler parameters even when the fragment branch is inactive.
            hoverShader.SetParameter("arcane_halo_texture", Texture.Transparent);
            _hoverHalo = null;
        }

        for (var i = _restore.Count - 1; i >= 0; i--)
        {
            var (sprite, index, layer) = _restore[i];
            if (!sprite.Comp.Deleted && _sprite.TryGetLayer(sprite.AsNullable(), index, out var current, false) && ReferenceEquals(current, layer))
                _sprite.RemoveLayer(sprite.AsNullable(), index, false);
        }

        _restore.Clear();
    }

    private bool PrepareHoverHalo(Entity<SpriteComponent> sprite, ShaderInstance outline, in OverlayDrawArgs args, Angle eyeRotation,
        Angle worldRotation, Vector2 worldPosition)
    {
        _hoverLayers.Clear();
        CollectLayers(sprite, eyeRotation, worldRotation, worldPosition, _hoverLayers);

        var worldToScreen = args.Viewport.GetWorldToLocalMatrix();
        var bounds = Box2.Empty;
        var found = false;
        AccumulateBounds(_hoverLayers.LampLayers, worldToScreen, ref bounds, ref found);
        AccumulateBounds(_hoverLayers.GlowLayers, worldToScreen, ref bounds, ref found);

        if (!found)
            return true;

        // Only render the small area around the hovered emitter, not another copy of the viewport.
        var left = Math.Clamp((int) MathF.Floor(bounds.Left) - 1, 0, args.Viewport.Size.X);
        var right = Math.Clamp((int) MathF.Ceiling(bounds.Right) + 1, 0, args.Viewport.Size.X);
        var top = Math.Clamp((int) MathF.Floor(bounds.Bottom) - 1, 0, args.Viewport.Size.Y);
        var bottom = Math.Clamp((int) MathF.Ceiling(bounds.Top) + 1, 0, args.Viewport.Size.Y);
        if (right <= left || bottom <= top)
            return true;

        var sizePx = new Vector2i(right - left, bottom - top);
        if (_hoverTarget == null || _hoverTarget.Size.X < sizePx.X || _hoverTarget.Size.Y < sizePx.Y)
        {
            var previousSize = _hoverTarget?.Size ?? Vector2i.Zero;
            _hoverTarget?.Dispose();
            var rounded = new Vector2i(
                Math.Max(previousSize.X, (sizePx.X + 31) & ~31),
                Math.Max(previousSize.Y, (sizePx.Y + 31) & ~31));
            _hoverTarget = _clyde.CreateRenderTarget(rounded, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "arcane-hover-halo");
        }

        var screenToTarget = worldToScreen * Matrix3x2.CreateTranslation(-left, -top);
        var handle = args.RenderHandle.DrawingHandleScreen;
        args.RenderHandle.RenderInRenderTarget(_hoverTarget, () =>
        {
            DrawHoverLayers(handle, _lightHalo, _hoverLayers.LampLayers, screenToTarget);
            DrawHoverLayers(handle, _unshadedHalo, _hoverLayers.GlowLayers, screenToTarget);
        }, new Color(0f, 0f, 0f, 0f)); // The halo texture is premultiplied; clear to transparent black.

        var viewportSize = (Vector2) args.Viewport.Size;
        outline.SetParameter("arcane_halo_texture", _hoverTarget.Texture);
        outline.SetParameter("arcane_viewport_size", viewportSize);
        outline.SetParameter("arcane_halo_size", (Vector2) _hoverTarget.Size);
        outline.SetParameter("arcane_halo_rect", new Vector4(left, viewportSize.Y - bottom, right, viewportSize.Y - top));
        outline.SetParameter("arcane_halo_active", true);
        _hoverHalo = outline;
        return true;
    }

    private static void AccumulateBounds(List<(Matrix3x2 Matrix, Texture Texture, Color Color)> layers,
        Matrix3x2 worldToScreen, ref Box2 bounds, ref bool found)
    {
        foreach (var layer in layers)
        {
            var size = (layer.Texture.Size + new Vector2i(HaloMargin * 2, HaloMargin * 2)) / (float) EyeManager.PixelsPerMeter;
            var layerBounds = Matrix3x2.Multiply(layer.Matrix, worldToScreen)
                .TransformBox(Box2.FromDimensions(size / -2, size));
            bounds = found ? bounds.Union(layerBounds) : layerBounds;
            found = true;
        }
    }

    private static void DrawHoverLayers(DrawingHandleScreen handle, ShaderInstance shader,
        List<(Matrix3x2 Matrix, Texture Texture, Color Color)> layers, Matrix3x2 worldToTarget)
    {
        if (layers.Count == 0)
            return;

        handle.UseShader(shader);
        foreach (var layer in layers)
        {
            var texture = layer.Texture;
            var size = (texture.Size + new Vector2i(HaloMargin * 2, HaloMargin * 2)) / (float) EyeManager.PixelsPerMeter;
            var region = new UIBox2(-HaloMargin, -HaloMargin, texture.Width + HaloMargin, texture.Height + HaloMargin);
            // Screen drawing takes its top edge first, so flip the local Y axis before applying world transforms.
            handle.SetTransform(Matrix3x2.CreateScale(1, -1) * layer.Matrix * worldToTarget);
            handle.DrawTextureRectRegion(texture, new UIBox2(-size.X / 2, -size.Y / 2, size.X / 2, size.Y / 2), region, layer.Color);
        }

        handle.UseShader(null);
    }

    private ShaderInstance GetShader(HaloKey key)
    {
        if (_active.TryGetValue(key, out var shader))
            return shader;

        var pool = key.Lamp ? _lampPool : _glowPool;
        var index = key.Lamp ? _lampsUsed++ : _glowsUsed++;
        if (index == pool.Count)
        {
            var created = (key.Lamp ? _lightSpriteHalo : _unshadedSpriteHalo).Duplicate();
            ApplyHaloParams(created);
            pool.Add(created);
        }

        shader = pool[index];
        shader.SetParameter("frame_size", key.FrameSize);
        shader.SetParameter("axes", key.Axes);
        _active.Add(key, shader);
        return shader;
    }


    private void PruneLayerCache(TimeSpan now)
    {
        if (now < _nextLayerCachePrune)
            return;

        _nextLayerCachePrune = now + LayerCacheIdleTime;
        var cutoff = now - LayerCacheIdleTime;
        // A copied layer retains its owning sprite. Retire unused copies even when their source leaves the view.
        foreach (var (layer, cached) in _layers)
        {
            if (cached.LastUsed <= cutoff)
                _expiredLayers.Add(layer);
        }

        foreach (var layer in _expiredLayers)
            _layers.Remove(layer);

        _expiredLayers.Clear();
    }

    private void PrepareLayers(Entity<SpriteComponent> sprite, Angle eyeRotation, Angle worldRotation, TimeSpan now)
    {
        var comp = sprite.Comp;
        var angle = (worldRotation + eyeRotation).Reduced().FlipPositive();
        var cardinal = comp is { NoRotation: false, SnapCardinals: true } ? angle.RoundToCardinalAngle() : Angle.Zero;
        var entityMatrix = Matrix3Helpers.CreateTransform(Vector2.Zero, comp.NoRotation ? -eyeRotation : worldRotation - cardinal);
        var spriteMatrix = Matrix3x2.Multiply(comp.LocalMatrix, entityMatrix);

        var layers = (IReadOnlyList<ISpriteLayer>) comp.AllLayers;
        var count = layers.Count;
        for (var i = 0; i < count; i++)
        {
            if (layers[i] is not Layer { Visible: true, Blank: false, CopyToShaderParameters: null, ShaderPrototype: { } proto } layer ||
                proto != LightGlowShader && proto != UnshadedShader)
            {
                continue;
            }

            var state = layer.ActualState;
            var dir = state == null ? RsiDirection.South : Layer.GetDirection(state.RsiDirections, angle);
            layer.GetLayerDrawMatrix(dir, out var layerMatrix);
            var frame = layer.PixelSize;
            if (frame.X <= 0 || frame.Y <= 0)
                continue;

            var matrix = Matrix3x2.Multiply(layerMatrix, LayerSpriteMatrix(comp, layer, spriteMatrix, Vector2.Zero, worldRotation, eyeRotation, angle));
            var axes = new Vector4(matrix.M11, matrix.M12, matrix.M21, matrix.M22) / EyeManager.PixelsPerMeter;
            var shader = GetShader(new HaloKey(proto == LightGlowShader, (Vector2) frame, axes));
            // The halo is a separate draw after every original layer. Its geometry grows only on the GPU.
            // Copying the source layer preserves the exact CPU bounds and the current directional/animated frame.
            var stateKey = new LayerKey(layer.Texture, layer.RSI, layer.State, layer.ActualState, layer.Scale,
                layer.Offset, layer.Rotation, layer.RenderingStrategy);
            if (!_layers.TryGetValue(layer, out var cached))
            {
                cached = new HaloLayerCache();
                _layers.Add(layer, cached);
            }

            cached.LastUsed = now;
            if (cached.Halo is null || stateKey != cached.Key)
            {
                cached.Key = stateKey;
#pragma warning disable CS0612 // SpriteSystem has no public layer-copy API.
                cached.Halo = new Layer(layer, comp);
#pragma warning restore CS0612
            }

            var halo = cached.Halo;
            halo.AnimationFrame = layer.AnimationFrame;
            halo.DirOffset = layer.DirOffset;
            halo.Color = layer.Color;
            var index = _sprite.AddLayer(sprite.AsNullable(), halo);
            comp.LayerSetShader(index, shader);
            _restore.Add((sprite, index, halo));
        }
    }

    private static bool FitsViewport(in Box2Rotated viewport, in Box2 bounds)
    {
        return viewport.Contains(bounds.BottomLeft)
            && viewport.Contains(bounds.BottomRight)
            && viewport.Contains(bounds.TopLeft)
            && viewport.Contains(bounds.TopRight);
    }

    private HaloDepthPass PassForDepth(int depth)
    {
        // Select by source depth; the pass itself runs one step later so a source does not cover its own halo.
        for (var i = _passes.Length - 1; i > 0; i--)
            if (depth >= _passes[i].SourceDepth)
                return _passes[i];

        return _passes[0];
    }

    /// <param name="margin">Texels to draw past the frame on every side, room for a halo to spread into.</param>
    private static void DrawLayers(DrawingHandleWorld handle, ShaderInstance shader, List<(Matrix3x2 Matrix, Texture Texture, Color Color)> layers, int margin)
    {
        handle.UseShader(shader);
        foreach (var layer in layers)
            DrawLayer(handle, layer, margin);
    }

    private static void DrawLayer(DrawingHandleWorld handle, (Matrix3x2 Matrix, Texture Texture, Color Color) layer, int margin)
    {
        var texture = layer.Texture;
        var size = (texture.Size + new Vector2i(margin * 2, margin * 2)) / (float) EyeManager.PixelsPerMeter;
        var region = new UIBox2(-margin, -margin, texture.Width + margin, texture.Height + margin);
        handle.SetTransform(layer.Matrix);
        handle.DrawTextureRectRegion(texture, Box2.FromDimensions(size / -2, size), layer.Color, region);
    }

    private ViewportGlow CreateViewportGlow(IClydeViewport viewport)
    {
        var glow = new ViewportGlow(_activeViewports);
        _activeViewports.Add(glow);
        return glow;
    }

    internal void QueueSourceRefresh(EntityUid uid, SpriteComponent sprite)
    {
        if (_activeViewports.Count == 0 || _ghostQuery.HasComponent(uid) ||
            !HasLayer(sprite, LightGlowShader) && !HasLayer(sprite, UnshadedShader))
            return;

        foreach (var glow in _activeViewports)
            glow.Pending.Add(uid);
    }

    internal void RemoveSource(EntityUid uid)
    {
        foreach (var glow in _activeViewports)
        {
            glow.Pending.Remove(uid);
            glow.Sprites.Remove(uid);
        }
    }

    private void RefreshSource(ViewportGlow glow, EntityUid uid)
    {
        if (!_spriteQuery.TryComp(uid, out var sprite) || _ghostQuery.HasComponent(uid) ||
            !_entities.TryGetComponent(uid, out TransformComponent? xform) || xform.MapID != glow.Map)
        {
            glow.Sprites.Remove(uid);
            return;
        }

        var position = _transform.GetWorldPosition(xform);
        if (HasLayer(sprite, LightGlowShader))
        {
            if (_entities.TryGetComponent(uid, out PointLightComponent? light) &&
                glow.Bounds.Enlarged(light.Radius + light.Offset.Length()).Contains(position))
            {
                glow.Sprites[uid] = ((uid, sprite, xform), light);
                return;
            }
        }
        else if (HasLayer(sprite, UnshadedShader) && glow.Bounds.Contains(position))
        {
            glow.Sprites[uid] = ((uid, sprite, xform), null);
            return;
        }

        glow.Sprites.Remove(uid);
    }

    private void Scan(ViewportGlow glow, in OverlayDrawArgs args)
    {
        glow.Map = args.MapId;
        glow.NextScan = _timing.RealTime + ScanInterval;
        glow.Bounds = args.WorldAABB.Enlarged(ScanMargin);
        glow.Sprites.Clear();

        // Lamps come from the light tree: a lamp hidden behind a wall has left the sprite tree,
        // but has to be drawn as soon as it comes back.
        _lights.Clear();
        _lightTree.QueryAabb(_lights, args.MapId, glow.Bounds);

        foreach (var (uid, light, xform) in _lights)
        {
            if (_spriteQuery.TryComp(uid, out var sprite) && HasLayer(sprite, LightGlowShader) && !_ghostQuery.HasComponent(uid))
                glow.Sprites[uid] = ((uid, sprite, xform), light);
        }

        _scanned.Clear();
        _spriteTree.QueryAabb(_scanned, args.MapId, glow.Bounds);

        foreach (var entry in _scanned)
        {
            var (uid, sprite, _) = entry;
            if (glow.Sprites.ContainsKey(uid) || _ghostQuery.HasComponent(uid))
                continue;

            if (HasLayer(sprite, LightGlowShader))
            {
                if (_entities.TryGetComponent(uid, out PointLightComponent? light))
                    glow.Sprites[uid] = (entry, light);
            }
            else if (HasLayer(sprite, UnshadedShader))
            {
                glow.Sprites[uid] = (entry, null);
            }
        }
    }

    /// <summary>
    /// Whether a post shader other than an outline changes how the sprite looks. Outlines only add an edge, so
    /// hovering an item keeps its glow.
    /// </summary>
    private bool HasHidingPostShader(SpriteComponent sprite)
    {
        foreach (var postShader in _sprite.GetPostShaders(sprite))
        {
            if (postShader.Id is not (ContentPostShaderIds.InteractionOutline
                or ContentPostShaderIds.TargetOutline
                or ContentPostShaderIds.DragDropOutline))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasLayer(SpriteComponent sprite, ProtoId<ShaderPrototype> shader)
    {
        var layers = (IReadOnlyList<ISpriteLayer>) sprite.AllLayers;
        for (var i = 0; i < layers.Count; i++)
        {
            if (layers[i] is Layer { ShaderPrototype: { } proto } && proto == shader)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Mirrors how <see cref="SpriteSystem.RenderSprite(Entity{SpriteComponent}, DrawingHandleWorld, Angle, Angle, Vector2, IReadOnlyList{PostShaderEntry}?)"/>
    /// places each layer, for the glow layers only.
    /// </summary>
    private void CollectLayers(Entity<SpriteComponent> sprite, Angle eyeRotation, Angle worldRotation, Vector2 worldPosition, HaloDepthPass pass)
    {
        var comp = sprite.Comp;
        var angle = (worldRotation + eyeRotation).Reduced().FlipPositive();
        var cardinal = comp is { NoRotation: false, SnapCardinals: true } ? angle.RoundToCardinalAngle() : Angle.Zero;
        var entityMatrix = Matrix3Helpers.CreateTransform(worldPosition, comp.NoRotation ? -eyeRotation : worldRotation - cardinal);
        var spriteMatrix = Matrix3x2.Multiply(comp.LocalMatrix, entityMatrix);
        Direction? overrideDirection = comp.EnableDirectionOverride ? comp.DirectionOverride : null;

        var layers = (IReadOnlyList<ISpriteLayer>) comp.AllLayers;
        for (var i = 0; i < layers.Count; i++)
        {
            if (layers[i] is not Layer layer)
                continue;

            if (!layer.Visible || layer.Blank || layer.CopyToShaderParameters != null)
                continue;

            if (layer.ShaderPrototype is not { } proto || proto != LightGlowShader && proto != UnshadedShader)
                continue;

            var state = layer.ActualState;
            var dir = state == null ? RsiDirection.South : Layer.GetDirection(state.RsiDirections, angle);
            layer.GetLayerDrawMatrix(dir, out var layerMatrix);

            if (overrideDirection != null && state != null)
                dir = overrideDirection.Value.Convert(state.RsiDirections);
            dir = dir.OffsetRsiDir(layer.DirOffset);

            var texture = state != null ? state.GetFrame(dir, layer.AnimationFrame) : layer.Texture;
            if (texture == null)
                continue;

            var matrix = Matrix3x2.Multiply(layerMatrix, LayerSpriteMatrix(comp, layer, spriteMatrix, worldPosition, worldRotation, eyeRotation, angle));
            var target = proto == LightGlowShader ? pass.LampLayers : pass.GlowLayers;
            target.Add((matrix, texture, comp.Color * layer.Color));
        }
    }

    private static Matrix3x2 LayerSpriteMatrix(SpriteComponent sprite, Layer layer, Matrix3x2 spriteMatrix, Vector2 worldPosition, Angle worldRotation, Angle eyeRotation, Angle angle)
    {
        if (!sprite.GranularLayersRendering)
            return spriteMatrix;

        var rotation = layer.RenderingStrategy switch
        {
            LayerRenderingStrategy.Default => worldRotation,
            LayerRenderingStrategy.SnapToCardinals => worldRotation - angle.RoundToCardinalAngle(),
            LayerRenderingStrategy.NoRotation => -eyeRotation,
            _ => (Angle?) null,
        };

        return rotation is { } rot
            ? Matrix3x2.Multiply(sprite.LocalMatrix, Matrix3Helpers.CreateTransform(worldPosition, rot))
            : spriteMatrix;
    }

    private static Vector2 PixelSnapOffset(Vector2 worldPosition, Vector2 viewPosition, Angle viewRotation, Vector2 viewScale, Vector2 viewportSize)
    {
        var screenPosition = viewRotation.RotateVec(worldPosition - viewPosition) * viewScale + viewportSize / 2f;
        var screenOffset = screenPosition.Rounded() - screenPosition;
        return (-viewRotation).RotateVec(screenOffset / viewScale);
    }

    protected override void DisposeBehavior()
    {
        RestoreLayers();
        _cfg.UnsubValueChanged(ArcaneCCVars.LightingShaderQuality, OnQualityChanged);
        _cfg.UnsubValueChanged(ArcaneCCVars.LightingHaloSamples, OnHaloSamplesChanged);
        _unshadedHalo.Dispose();
        _lightHalo.Dispose();
        _unshadedSpriteHalo.Dispose();
        _lightSpriteHalo.Dispose();
        foreach (var shader in _lampPool)
            shader.Dispose();
        foreach (var shader in _glowPool)
            shader.Dispose();

        foreach (var pass in _passes)
        {
            OverlayManager.RemoveOverlay(pass);
            pass.Dispose();
        }

        _hoverTarget?.Dispose();
        _viewports.Dispose();
        _layers.Clear();

        base.DisposeBehavior();
    }

    private readonly record struct LayerKey(
        Texture? Texture, RSI? Rsi, RSI.StateId State, RSI.State? EffectiveState,
        Vector2 Scale, Vector2 Offset, Angle Rotation, LayerRenderingStrategy RenderingStrategy);

    private sealed class HaloLayerCache
    {
        public Layer? Halo;
        public LayerKey Key;
        public TimeSpan LastUsed;
    }

    private readonly record struct HaloKey(bool Lamp, Vector2 FrameSize, Vector4 Axes);

    private abstract class HaloDepthPass : Overlay
    {
        private readonly GlowHaloOverlay _owner;
        public readonly int SourceDepth;
        public readonly List<(Matrix3x2 Matrix, Texture Texture, Color Color)> GlowLayers = new();
        public readonly List<(Matrix3x2 Matrix, Texture Texture, Color Color)> LampLayers = new();

        public override OverlaySpace Space => _owner._strong && (GlowLayers.Count != 0 || LampLayers.Count != 0)
            ? OverlaySpace.WorldSpaceEntities
            : OverlaySpace.None;

        protected HaloDepthPass(GlowHaloOverlay owner, int depth)
        {
            _owner = owner;
            SourceDepth = depth;
            ZIndex = depth + 1;
        }

        public void Clear()
        {
            GlowLayers.Clear();
            LampLayers.Clear();
        }

        protected override void Draw(in OverlayDrawArgs args)
        {
            var handle = args.WorldHandle;
            if (GlowLayers.Count != 0)
                DrawLayers(handle, _owner._unshadedHalo, GlowLayers, HaloMargin);
            if (LampLayers.Count != 0)
                DrawLayers(handle, _owner._lightHalo, LampLayers, HaloMargin);

            handle.UseShader(null);
            handle.SetTransform(Matrix3x2.Identity);
        }
    }

    // The overlay manager registers one instance per type.
    private sealed class HaloDepthPass<TDepth>(GlowHaloOverlay owner, int depth) : HaloDepthPass(owner, depth) { }
    private readonly struct HoverPass { }
    private readonly struct BelowSprites { }
    private readonly struct LowFloors { }
    private readonly struct FloorObjects { }
    private readonly struct HighFloorObjects { }
    private readonly struct Walls { }
    private readonly struct WallTops { }
    private readonly struct Objects { }
    private readonly struct SmallObjects { }
    private readonly struct WallMountedItems { }
    private readonly struct LargeObjects { }
    private readonly struct Items { }
    private readonly struct BelowMobs { }
    private readonly struct Mobs { }
    private readonly struct OverMobs { }
    private readonly struct Doors { }
    private readonly struct BlastDoors { }
    private readonly struct Overdoors { }
    private readonly struct Effects { }

    /// <summary>
    /// The last scan of a viewport. Viewports can show different places, like camera monitors do.
    /// </summary>
    private sealed class ViewportGlow(HashSet<ViewportGlow> activeViewports) : IDisposable
    {
        public readonly Dictionary<EntityUid, (Entity<SpriteComponent, TransformComponent> Source, SharedPointLightComponent? Light)> Sprites = new();
        public readonly HashSet<EntityUid> Pending = new();
        public Box2 Bounds;
        public MapId Map = MapId.Nullspace;
        public TimeSpan NextScan;

        public void Dispose()
        {
            activeViewports.Remove(this);
        }
    }
}
