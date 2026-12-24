using System.Diagnostics;
using System.Linq;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Client.Construction;
using Content.Client.Damage;
using Content.Client.Doors;
using Content.Client.IconSmoothing;
using Content.Client.IconSmoothing.Smoothings;
using Content.Client.RCD;
using Content.Client.Sprites;
using Content.Client.Wires.Visualizers;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Tools.Components;
using Robust.Client.Animations;
using Robust.Client.Placement;
using Robust.Client.ResourceManagement;
using Robust.Shared.Map;

namespace Content.Arcane.Client.EnvironmentThemes;

/// <summary>
/// Local environment presentation, derived from native atlases without mutating prototype or gameplay state.
/// </summary>
public sealed partial class EnvironmentThemeSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private PlacementSystem _placementManager = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private IconSmoothSystem _iconSmooth = default!;
    [Dependency] private ConstructionSystem _construction = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private AnimationPlayerSystem _animations = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SecretDoorThemeVisualizerSystem _secretDoorVisualizer = default!;

    private const int SynchronousSpawnsPerFrame = 32;
    private const int EntitiesPerFrame = 128;
    private static readonly double FrameBudgetTicks = Stopwatch.Frequency * 0.0015;
    private static readonly Vector2 DockingClampOffset = new(0, -1);
    private const string DockingClampState = "docking-clamp";

    private static readonly Enum[] EffectLayerKeys =
    [
        DoorVisualLayers.BaseUnlit,
        DoorVisualLayers.BaseBolted,
        DoorVisualLayers.BaseEmergencyAccess,
        WiresVisualLayers.MaintenancePanel,
        DoorVisualLayers.BaseEmagging,
        FirelockVisualLayersPressure.Base,
        FirelockVisualLayersTemperature.Base,
    ];

    private readonly Dictionary<ProtoId<EnvironmentThemePrototype>, Dictionary<ResPath, List<EnvironmentThemeRule>>> _envRulesBySource = [];
    private readonly Dictionary<ProtoId<AirlockThemePrototype>, Dictionary<ResPath, List<AirlockThemeRule>>> _airlockRulesBySource = [];
    private readonly Dictionary<EntProtoId, List<EntProtoId>> _prototypeLineages = [];
    private readonly HashSet<ResPath> _allTrackedSourceRsis = [];
    private readonly HashSet<EntProtoId> _themedEntityPrototypes = [];
    private readonly HashSet<EntProtoId> _untrackedEntityPrototypes = [];
    private readonly Dictionary<ResPath, RSI> _resolvedRsiCache = [];
    private readonly HashSet<ResPath> _missingRsis = [];
    private readonly Dictionary<(EntProtoId Prototype, ProtoId<EnvironmentThemePrototype> Environment, ProtoId<AirlockThemePrototype> Airlock), List<IDirectionalTextureProvider>> _prototypeTextureCache = [];
    private readonly HashSet<EntityUid> _indexedEntities = [];
    private readonly HashSet<EntityUid> _constructionGhosts = [];
    private readonly HashSet<EntityUid> _initializedAirlocks = [];
    private readonly HashSet<EntityUid> _visibleEntities = [];
    private readonly List<EntityUid> _transitionSnapshot = [];
    private readonly Queue<EntityUid> _startupQueue = [];
    private readonly Queue<EntityUid> _visibleQueue = [];
    private readonly Queue<EntityUid> _backgroundQueue = [];

    private int _generation;
    private int _synchronousSpawns;

    public ProtoId<EnvironmentThemePrototype> EnvironmentTheme { get; private set; }
    public ProtoId<AirlockThemePrototype> AirlockTheme { get; private set; }

    /// <summary>
    /// Notifies local controls when the effective selection changes.
    /// </summary>
    public event Action? OnStateChanged;

    public override void Initialize()
    {
        base.Initialize();
        // Sprite startup is owned by the engine's component tree. This public callback runs after every
        // ComponentInit, before Spawn returns, without competing for that component's exclusive subscription.
        EntityManager.EntityInitialized += OnEntityInitialized;
        EntityManager.EntityDeleted += OnEntityDeleted;
        EntityManager.ComponentRemoved += OnComponentRemoved;
        SubscribeLocalEvent<ConstructionGhostComponent, ConstructionGhostVisualsAppliedEvent>(OnGhostVisualsApplied);
        SubscribeLocalEvent<SpriteComponent, DoorPaintableBaseRsiAppliedEvent>(OnPainted);
        SubscribeLocalEvent<AirlockComponent, AirlockVisualStatesInitializedEvent>(OnAirlockInitialized);
        SubscribeLocalEvent<EnvironmentThemeBaselineComponent, AppearanceChangeEvent>(OnThemeAppearanceChange, after: [typeof(DoorSystem), typeof(DamageVisualsSystem)]);
        SubscribeLocalEvent<ResolvePrototypeIconEvent>(OnResolveIcon);
        SubscribeLocalEvent<ResolvePrototypeTexturesEvent>(OnResolveTextures);
        SubscribeLocalEvent<ShouldUseEntityPreviewIconEvent>(OnEntityPreview);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);

        RebuildRules();
        (EnvironmentTheme, AirlockTheme) = EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, null, null);
        InitializeServerState();
    }

    public override void Shutdown()
    {
        ShutdownServerState();
        EntityManager.EntityInitialized -= OnEntityInitialized;
        EntityManager.EntityDeleted -= OnEntityDeleted;
        EntityManager.ComponentRemoved -= OnComponentRemoved;
        base.Shutdown();
    }

    private void RebuildRules()
    {
        _envRulesBySource.Clear();
        _airlockRulesBySource.Clear();
        _allTrackedSourceRsis.Clear();
        _themedEntityPrototypes.Clear();
        _untrackedEntityPrototypes.Clear();
        _resolvedRsiCache.Clear();
        _missingRsis.Clear();
        _prototypeTextureCache.Clear();
        _prototypeLineages.Clear();

        foreach (var theme in _prototypes.EnumeratePrototypes<EnvironmentThemePrototype>())
        {
            var rules = new Dictionary<ResPath, List<EnvironmentThemeRule>>();
            foreach (var rule in theme.Rules)
            {
                if (!rules.TryGetValue(rule.SourceRsi, out var variants))
                    rules.Add(rule.SourceRsi, variants = []);
                variants.Add(rule);
                _allTrackedSourceRsis.Add(rule.SourceRsi);
            }
            _envRulesBySource.Add(theme.ID, rules);
        }

        foreach (var theme in _prototypes.EnumeratePrototypes<AirlockThemePrototype>())
        {
            var rules = new Dictionary<ResPath, List<AirlockThemeRule>>();
            foreach (var rule in theme.AirlockRules)
            {
                if (!rules.TryGetValue(rule.SourceBodyRsi, out var variants))
                    rules.Add(rule.SourceBodyRsi, variants = []);
                variants.Add(rule);
                _allTrackedSourceRsis.Add(rule.SourceBodyRsi);
            }
            _airlockRulesBySource.Add(theme.ID, rules);
        }

        foreach (var prototype in _prototypes.EnumeratePrototypes<EntityPrototype>())
        {
            if (HasTrackedSpriteOrIcon(prototype))
                _themedEntityPrototypes.Add(prototype.ID);
        }
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<EnvironmentThemePrototype>() && !args.WasModified<AirlockThemePrototype>())
        {
            if (args.TryGetModified<EntityPrototype>(out var modified))
                RefreshEntityPrototypes(modified);
            return;
        }

        RebuildRules();
        (ServerEnvironmentTheme, ServerAirlockTheme) = ResolveServerThemePair();
        (EnvironmentTheme, AirlockTheme) = ResolveEffectiveTheme();
        var query = EntityQueryEnumerator<SpriteComponent>();
        while (query.MoveNext(out var uid, out var sprite))
        {
            if (!HasComp<ConstructionGhostComponent>(uid) && HasTrackedRsi(sprite))
                _indexedEntities.Add(uid);
        }
        QueueTransition();
        OnStateChanged?.Invoke();
    }

    private void RefreshEntityPrototypes(HashSet<string> modified)
    {
        _prototypeLineages.Clear();
        foreach (var id in modified)
        {
            _themedEntityPrototypes.Remove(id);
            _untrackedEntityPrototypes.Remove(id);
        }

        // An icon can change without changing its ID or the active theme pair.
        foreach (var key in _prototypeTextureCache.Keys)
        {
            if (modified.Contains(key.Prototype.Id))
                _prototypeTextureCache.Remove(key);
        }

        RefreshConstructionPreviews(modified);
    }

    private bool HasTrackedSpriteOrIcon(EntityPrototype prototype)
    {
        return prototype.TryComp(out SpriteComponent? sprite, Factory) && HasTrackedRsi(sprite)
            || prototype.TryComp(out IconComponent? icon, Factory) && _allTrackedSourceRsis.Contains(icon.Icon.RsiPath);
    }

    private bool HasTrackedRsi(SpriteComponent sprite)
    {
        if (NormalizeRsiPath(sprite.BaseRSI) is { } path && _allTrackedSourceRsis.Contains(path))
            return true;

        foreach (var layer in sprite.AllLayers)
        {
            if (NormalizeRsiPath(layer.Rsi) is { } layerPath && _allTrackedSourceRsis.Contains(layerPath))
                return true;
        }
        return false;
    }

    private bool IsNativePair()
    {
        return _envRulesBySource[EnvironmentTheme].Count == 0 && _airlockRulesBySource[AirlockTheme].Count == 0;
    }

    private void OnEntityInitialized(Entity<MetaDataComponent> initialized)
    {
        if (!TryComp<SpriteComponent>(initialized, out var sprite))
            return;
        var entity = new Entity<SpriteComponent>(initialized.Owner, sprite);
        if (HasComp<ConstructionGhostComponent>(entity) || !HasTrackedRsi(entity.Comp))
            return;

        _indexedEntities.Add(entity);
        if (initialized.Comp.EntityPrototype is { } prototype)
            _themedEntityPrototypes.Add(prototype.ID);
        if (IsNativePair())
            return;

        if (Transform(entity).MapID == MapId.Nullspace || _synchronousSpawns++ < SynchronousSpawnsPerFrame)
            ApplyToEntity(entity);
        else
            _startupQueue.Enqueue(entity);
    }

    private void OnEntityDeleted(Entity<MetaDataComponent> entity)
    {
        _indexedEntities.Remove(entity);
        _initializedAirlocks.Remove(entity);
        _constructionGhosts.Remove(entity);
    }

    private void OnComponentRemoved(RemovedComponentEventArgs args)
    {
        var uid = args.BaseArgs.Owner;
        if (args.BaseArgs.Component is SpriteComponent)
        {
            _indexedEntities.Remove(uid);
            _initializedAirlocks.Remove(uid);
        }
        if (args.BaseArgs.Component is ConstructionGhostComponent)
            _constructionGhosts.Remove(uid);
        if (args.BaseArgs.Component is AirlockComponent)
            _initializedAirlocks.Remove(uid);
    }

    private void OnGhostVisualsApplied(Entity<ConstructionGhostComponent> entity, ref ConstructionGhostVisualsAppliedEvent args)
    {
        _constructionGhosts.Add(args.Ghost);
        _indexedEntities.Remove(args.Ghost);
    }

    private void OnPainted(Entity<SpriteComponent> entity, ref DoorPaintableBaseRsiAppliedEvent args)
    {
        _indexedEntities.Add(args.Entity);
        if (!TryComp<EnvironmentThemeBaselineComponent>(entity, out var baseline) && IsNativePair())
            return;

        baseline ??= CaptureBaseline(entity);
        baseline.NativeBaseRsi = args.BaseRsi;
        baseline.NativeBaseRsiPath = NormalizeRsiPath(args.BaseRsi);
        ApplyToEntity(args.Entity);
    }

    private void OnAirlockInitialized(Entity<AirlockComponent> entity, ref AirlockVisualStatesInitializedEvent args)
    {
        _initializedAirlocks.Add(entity);
        if (HasComp<EnvironmentThemeBaselineComponent>(entity))
            ApplyToEntity(entity);
    }

    private void OnThemeAppearanceChange(Entity<EnvironmentThemeBaselineComponent> entity, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        var sprite = new Entity<SpriteComponent>(entity.Owner, args.Sprite);
        // DamageVisuals may have recreated its keyed overlay above newly added sprite layers.
        ApplyDamageOverlay(sprite, entity.Comp);
        _secretDoorVisualizer.RefreshAppearance(sprite, args.Component);
    }

    /// <summary>
    /// Selects the local presentation; null or invalid selections use the prototype-defined defaults.
    /// </summary>
    public void ApplyTheme(string? environment, string? airlock = null)
    {
        var pair = EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, environment, airlock);
        if (pair.Environment == EnvironmentTheme && pair.Airlock == AirlockTheme)
            return;

        (EnvironmentTheme, AirlockTheme) = pair;
        QueueTransition();
        OnStateChanged?.Invoke();
    }

    private void RefreshConstructionPreviews(HashSet<string>? modified = null)
    {
        foreach (var uid in _constructionGhosts)
        {
            if (!TryComp<ConstructionGhostComponent>(uid, out var ghost)
                || modified != null && (ghost.TargetPrototype is not { } target || !modified.Contains(target.Id)))
                continue;

            if (TryComp<SpriteComponent>(uid, out var sprite))
                _construction.ApplyGhostVisuals((uid, ghost, sprite));
        }

        if (_placementManager.Hijack is not ConstructionPlacementHijack hijack)
            return;

        if (modified == null || hijack.CurrentPrototype is { } recipe
            && _construction.TryGetRecipePrototype(recipe.ID, out var prototype) && modified.Contains(prototype))
            hijack.RefreshTextures();
    }

    private void QueueTransition()
    {
        _generation++;
        _startupQueue.Clear();
        _visibleQueue.Clear();
        _backgroundQueue.Clear();
        _transitionSnapshot.Clear();
        _transitionSnapshot.AddRange(_indexedEntities);

        RefreshConstructionPreviews();

        _visibleEntities.Clear();
        var mapId = _eye.CurrentEye.Position.MapId;
        if (mapId != MapId.Nullspace)
            _lookup.GetEntitiesIntersecting(mapId, _eye.GetWorldViewbounds().CalcBoundingBox(), _visibleEntities);

        foreach (var uid in _transitionSnapshot)
        {
            if (!TryComp(uid, out TransformComponent? xform))
                continue;

            if (xform.MapID == MapId.Nullspace)
                ApplyToEntity(uid);
            else if (_visibleEntities.Contains(uid))
                _visibleQueue.Enqueue(uid);
            else
                _backgroundQueue.Enqueue(uid);
        }
        _transitionSnapshot.Clear();
        _visibleEntities.Clear();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        _synchronousSpawns = 0;
        var start = Stopwatch.GetTimestamp();
        for (var processed = 0; processed < EntitiesPerFrame; processed++)
        {
            if (Stopwatch.GetTimestamp() - start >= FrameBudgetTicks)
                break;
            if (!_startupQueue.TryDequeue(out var uid) && !_visibleQueue.TryDequeue(out uid) && !_backgroundQueue.TryDequeue(out uid))
                break;
            if (!_indexedEntities.Contains(uid)
                || TryComp<EnvironmentThemeBaselineComponent>(uid, out var baseline) && baseline.AppliedGeneration == _generation)
                continue;
            ApplyToEntity(uid);
        }
    }

    /// <summary>
    /// Applies the effective rules atomically from the entity's native baseline, including synchronous UI previews.
    /// </summary>
    public void ApplyToEntity(EntityUid uid)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite) || HasComp<ConstructionGhostComponent>(uid))
            return;

        var baseline = TryComp<EnvironmentThemeBaselineComponent>(uid, out var stored) ? stored : CaptureBaseline((uid, sprite));
        var prototype = GetVisualPrototype(uid);
        var environment = GetEnvironmentRule(baseline.NativeBaseRsiPath, prototype);
        var airlock = GetAirlockRule(baseline.NativeBaseRsiPath, prototype);
        var targetBase = baseline.NativeBaseRsi;
        RSI? effects = null;

        if (!TryResolveTargets(environment, airlock, ref targetBase, out effects))
        {
            environment = null;
            airlock = null;
            targetBase = baseline.NativeBaseRsi;
        }

        var entity = new Entity<SpriteComponent>(uid, sprite);
        // A smoothing key conflict must leave the entire appearance untouched. On success, the corners are
        // bound to their destination atlas so the base swap cannot look up legacy states in the native atlas.
        if (!TryPrepareSmoothing(entity, baseline, environment, targetBase, out var restoreSmoothing))
            return;

        var themed = environment != null || airlock != null;
        ApplyPinnedLayers(entity, baseline, themed);
        ApplyEffectLayers(entity, baseline, airlock, effects, restoreInherited: false);
        if (_initializedAirlocks.Contains(uid) && TryComp<DoorComponent>(uid, out var door))
            ApplyClosedPanel(entity, baseline, door, airlock);

        SpritePlaybackHelpers.SetBaseRsi(_sprite, entity, targetBase);
        ApplyEffectLayers(entity, baseline, airlock, effects, restoreInherited: true);
        if (!themed)
            RestorePinnedLayers(entity, baseline);
        if (restoreSmoothing != null)
            RestoreSmoothingInheritance(entity, baseline, restoreSmoothing);

        _secretDoorVisualizer.UpdateDisguise(entity, environment?.SecretDoor);
        ApplyDamageOverlay(entity, baseline);
        ApplyFacadeAlignment(entity, baseline, airlock, targetBase, effects);

        baseline.AppliedGeneration = _generation;
    }

    private EnvironmentThemeBaselineComponent CaptureBaseline(Entity<SpriteComponent> entity)
    {
        var baseline = EnsureComp<EnvironmentThemeBaselineComponent>(entity);
        baseline.NativeBaseRsi = entity.Comp.BaseRSI;
        baseline.NativeBaseRsiPath = NormalizeRsiPath(entity.Comp.BaseRSI);
        if (TryComp<IconSmoothComponent>(entity, out var smooth))
        {
            baseline.NativeSmoothStates = _iconSmooth.CloneSmoothingStates((entity.Owner, smooth));
            foreach (var definition in baseline.NativeSmoothStates)
            {
                foreach (var key in definition.EnumerateLayerKeys())
                {
                    if (TryGetKeyedLayer(entity, key, out var layer))
                        baseline.OriginalKeyedLayerRsis.TryAdd(key, layer.RSI);
                }
            }
        }
        return baseline;
    }

    private bool TryResolveTargets(EnvironmentThemeRule? environment, AirlockThemeRule? airlock, ref RSI? body, out RSI? effects)
    {
        effects = null;
        var bodyPath = airlock?.TargetBodyRsi ?? environment?.TargetRsi;
        if (bodyPath is { } target && !TryGetRsi(target, out body))
            return false;
        if (airlock != null && !TryGetRsi(airlock.TargetEffectsRsi, out effects))
            return false;
        return environment?.SecretDoor is not { } secret || TryGetRsi(secret.WallRsi, out _);
    }

    private bool TryGetRsi(ResPath path, out RSI? rsi)
    {
        if (_resolvedRsiCache.TryGetValue(path, out rsi))
            return true;
        if (_missingRsis.Contains(path))
            return false;
        if (_resources.TryGetResource<RSIResource>(SpriteSystem.TextureRoot / path, out var resource))
        {
            rsi = resource.RSI;
            _resolvedRsiCache.Add(path, rsi);
            return true;
        }
        _missingRsis.Add(path);
        Log.Error($"Environment theme RSI is missing: {path}");
        return false;
    }

    private void ApplyPinnedLayers(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline, bool themed)
    {
        var count = entity.Comp.AllLayers.Count();
        for (var i = 0; i < count; i++)
        {
            if (!_sprite.TryGetLayer(entity.AsNullable(), i, out var layer, false))
                continue;
            if (layer.State == DockingClampState && layer.Offset == DockingClampOffset
                && !baseline.OriginalPinnedUnnamedLayers.Any(entry => ReferenceEquals(entry.Layer, layer)))
                baseline.OriginalPinnedUnnamedLayers.Add((layer, layer.RSI));
        }

        foreach (var (layer, original) in baseline.OriginalPinnedUnnamedLayers)
        {
            if (!themed || !entity.Comp.AllLayers.Any(existing => ReferenceEquals(existing, layer)))
                continue;
            var target = original ?? baseline.NativeBaseRsi;
            if (layer.RSI != target)
                SetLayerRsiPreservingAnimation(layer, target);
        }
    }

    private void RestorePinnedLayers(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline)
    {
        foreach (var (layer, original) in baseline.OriginalPinnedUnnamedLayers)
        {
            if (entity.Comp.AllLayers.Any(existing => ReferenceEquals(existing, layer)) && layer.RSI != original)
                SetLayerRsiPreservingAnimation(layer, original);
        }
    }

    private void ApplyEffectLayers(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline,
        AirlockThemeRule? rule, RSI? effects, bool restoreInherited)
    {
        foreach (var key in EffectLayerKeys)
        {
            if (!TryGetKeyedLayer(entity, key, out var layer))
                continue;
            baseline.OriginalKeyedLayerRsis.TryAdd(key, layer.RSI);
            var target = rule != null ? effects : baseline.OriginalKeyedLayerRsis[key];
            if (layer.RSI != target && (target != null || restoreInherited))
            {
                RSI.StateId? state = null;
                if (Equals(key, WiresVisualLayers.MaintenancePanel) && baseline.HasOriginalClosedPanelState
                    && TryComp<DoorComponent>(entity, out var door) && CanSetClosedPanel(entity, door))
                    state = rule?.ClosedPanelSpriteState ?? baseline.OriginalClosedPanelState;
                SetLayerRsiPreservingAnimation(layer, target, state);
            }
        }

        if (!TryGetKeyedLayer(entity, WeldableLayers.BaseWelded, out var welded))
            return;
        baseline.OriginalKeyedLayerRsis.TryAdd(WeldableLayers.BaseWelded, welded.RSI);
        var native = baseline.OriginalKeyedLayerRsis[WeldableLayers.BaseWelded];
        var targetWeld = rule == null ? native : rule.KeepNativeWelded ? native ?? baseline.NativeBaseRsi : effects;
        if (welded.RSI != targetWeld && (targetWeld != null || restoreInherited))
            SetLayerRsiPreservingAnimation(welded, targetWeld);
    }

    private void ApplyDamageOverlay(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline)
    {
        if (!TryComp<DamageVisualsComponent>(entity, out var damage)
            || damage.TopMostLayerKey is not { } key
            || !TryGetKeyedLayer(entity, key, out var layer))
            return;

        baseline.OriginalKeyedLayerRsis.TryAdd(key, layer.RSI);
        var native = baseline.OriginalKeyedLayerRsis[key];
        var target = native;
        var rule = GetEnvironmentRule(NormalizeRsiPath(native), GetVisualPrototype(entity));
        if (rule != null && !TryGetRsi(rule.TargetRsi, out target))
            target = native;

        SetLayerRsiPreservingAnimation(layer, target);
    }

    private void SetLayerRsiPreservingAnimation(SpriteComponent.Layer layer, RSI? target, RSI.StateId? state = null)
    {
        if (layer.RSI == target)
            return;
        var previousState = layer.State;
        var time = layer.AnimationTime;
        _sprite.LayerSetRsi(layer, target, state);
        if (layer.State == previousState && time > 0)
            _sprite.LayerSetAnimationTime(layer, time);
    }

    private bool TryGetKeyedLayer(Entity<SpriteComponent> entity, object key,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SpriteComponent.Layer? layer)
    {
        layer = null;
        var found = key switch
        {
            string text => _sprite.LayerMapTryGet(entity.AsNullable(), text, out var index, false) ? index : -1,
            Enum value => _sprite.LayerMapTryGet(entity.AsNullable(), value, out var index, false) ? index : -1,
            _ => -1,
        };
        return found >= 0 && _sprite.TryGetLayer(entity.AsNullable(), found, out layer, false);
    }

    private bool TryPrepareSmoothing(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline,
        EnvironmentThemeRule? rule, RSI? targetBase, out IconSmoothComponent? restoreInheritance)
    {
        restoreInheritance = null;
        if (rule?.SecretDoor is { } secretDoor)
            return _secretDoorVisualizer.TryPrepareDisguise(entity, secretDoor);
        if (baseline.NativeSmoothStates == null || !TryComp<IconSmoothComponent>(entity, out var smooth))
            return true;

        var states = IconSmoothSystem.CloneSmoothingStates(baseline.NativeSmoothStates);
        var targetPath = NormalizeRsiPath(targetBase);
        if (rule?.Smoothing is { } profile)
        {
            for (var i = 0; i < states.Length; i++)
            {
                var native = states[i];
                var mask = new HashSet<string>(native.Mask);
                if (profile.MergeAltMask && native is CardinalCornerSpriteSmoothing cardinal)
                    mask.UnionWith(cardinal.AltMask);
                if (profile.MergeAltMask && native is AltDiagonalSpriteSmoothing diagonal)
                    mask.UnionWith(diagonal.AltMask);
                states[i] = new CornerSpriteSmoothing
                {
                    Base = profile.Base, Mask = mask, LegacyFrameOrder = profile.LegacyFrameOrder,
                    LayerKey = native.LayerKey, Index = native.Index, Shader = native.Shader,
                    RsiPath = targetPath,
                };
            }
            return _iconSmooth.TryReplaceSmoothingStates((entity.Owner, smooth, entity.Comp), states);
        }

        foreach (var state in states)
        {
            if (state is CornerSpriteSmoothing corner)
                corner.RsiPath ??= targetPath;
        }

        if (!_iconSmooth.TryReplaceSmoothingStates((entity.Owner, smooth, entity.Comp), states, recalculateNow: false))
            return false;

        restoreInheritance = smooth;
        return true;
    }

    private void RestoreSmoothingInheritance(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline,
        IconSmoothComponent smooth)
    {
        if (baseline.NativeSmoothStates is not { } nativeStates)
            return;

        // Use the final base atlas to select states once, then remove the temporary atlas bindings, not the layers.
        _iconSmooth.RefreshSpriteStates((entity.Owner, smooth));
        for (var i = 0; i < nativeStates.Length; i++)
        {
            var definition = nativeStates[i];
            if (definition is CornerSpriteSmoothing nativeCorner && smooth.States[i] is CornerSpriteSmoothing corner)
                corner.RsiPath = nativeCorner.RsiPath;

            foreach (var key in definition.EnumerateLayerKeys())
            {
                if (baseline.OriginalKeyedLayerRsis.TryGetValue(key, out var original)
                    && TryGetKeyedLayer(entity, key, out var layer) && layer.RSI != original)
                    _sprite.LayerSetRsi(layer, original);
            }
        }
    }

    private void ApplyClosedPanel(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline, DoorComponent door, AirlockThemeRule? rule)
    {
        for (var i = 0; i < door.ClosedSpriteStates.Count; i++)
        {
            var (key, state) = door.ClosedSpriteStates[i];
            if (!Equals(key, WiresVisualLayers.MaintenancePanel))
                continue;
            if (!baseline.HasOriginalClosedPanelState)
            {
                baseline.OriginalClosedPanelState = state;
                baseline.HasOriginalClosedPanelState = true;
            }
            var target = rule?.ClosedPanelSpriteState ?? baseline.OriginalClosedPanelState;
            if (target == null)
                return;
            door.ClosedSpriteStates[i] = (key, target);
            if (CanSetClosedPanel(entity, door) && TryGetKeyedLayer(entity, key, out var layer) && layer.State != target)
                _sprite.LayerSetRsiState(layer, target);
            return;
        }
    }

    private bool CanSetClosedPanel(EntityUid uid, DoorComponent door)
    {
        return door.State == DoorState.Closed && !_animations.HasRunningAnimation(uid, DoorComponent.OpenKey)
            && !_animations.HasRunningAnimation(uid, DoorComponent.CloseKey);
    }

    private void OnResolveIcon(ref ResolvePrototypeIconEvent args)
    {
        if (!args.Prototype.TryComp(out IconComponent? icon, Factory))
            return;
        var environment = GetEnvironmentRule(icon.Icon.RsiPath, args.Prototype.ID);
        var airlock = GetAirlockRule(icon.Icon.RsiPath, args.Prototype.ID);
        var target = airlock?.TargetBodyRsi ?? environment?.TargetRsi;
        if (target is not { } path || !TryGetRsi(path, out _))
            return;
        args.Icon = new SpriteSpecifier.Rsi(path, environment?.IconState ?? icon.Icon.RsiState);
    }

    private void OnResolveTextures(ref ResolvePrototypeTexturesEvent args)
    {
        if (IsNativePair() || !IsThemedPrototype(args.Prototype.ID))
            return;
        var key = ((EntProtoId) args.Prototype.ID, EnvironmentTheme, AirlockTheme);
        if (_prototypeTextureCache.TryGetValue(key, out var cached))
        {
            args.Textures = new(cached);
            return;
        }

        var textures = new List<IDirectionalTextureProvider>();
        var icon = new ResolvePrototypeIconEvent(args.Prototype);
        OnResolveIcon(ref icon);
        if (icon.Icon is { } specifier && TryGetRsi(specifier.RsiPath, out var rsi)
            && rsi != null && rsi.TryGetState(specifier.RsiState, out var state))
            textures.Add(state);
        else
            textures.AddRange(_sprite.GetPrototypeTextures(args.Prototype));
        _prototypeTextureCache.Add(key, textures);
        args.Textures = new(textures);
    }

    private void OnEntityPreview(ref ShouldUseEntityPreviewIconEvent args)
    {
        args.UseEntityPreview = IsThemedPrototype(args.Prototype);
    }

    private bool IsThemedPrototype(EntProtoId id)
    {
        if (_themedEntityPrototypes.Contains(id))
            return true;
        if (_untrackedEntityPrototypes.Contains(id) || !_prototypes.TryIndex(id, out var prototype))
            return false;

        // Lazy sprite preloading leaves prototype BaseRSI empty. Resolve only requested preview descriptors,
        // rather than retaining composed YAML mappings for every entity prototype during client startup.
        if (HasTrackedSpriteOrIcon(prototype)
            || PrototypeSpriteHelpers.EnumerateRsiPaths(_prototypes, prototype).Any(_allTrackedSourceRsis.Contains))
        {
            _themedEntityPrototypes.Add(id);
            return true;
        }
        _untrackedEntityPrototypes.Add(id);
        return false;
    }

    /// <summary>
    /// Canonical path relative to Textures, suitable for matching native RSI resources to theme rules.
    /// </summary>
    public static ResPath? NormalizeRsiPath(RSI? rsi)
    {
        if (rsi == null)
            return null;
        var path = rsi.Path.ToString().Replace('\\', '/').TrimStart('/');
        const string prefix = "Textures/";
        return new ResPath(path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path);
    }
}
