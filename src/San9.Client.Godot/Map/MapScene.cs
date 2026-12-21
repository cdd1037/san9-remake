using Godot;
using San9.Application.Presentation;
using San9.Content.Maps;
using San9.Core.Domain;
using San9.Rendering;

namespace San9.Client.Godot;

// Display inputs shared by cameras; sampling caches and the playback clock are explicit dependencies.
internal sealed partial class MapScene
{
    public MapPlayback Playback { get; }
    public TurnDayPresentation? Day { get; }
    private readonly Dictionary<int, UnitVisualState> _unitStates;
    private readonly Func<double> _positionTime;
    private double ElevationAt(double x, double y) => MapGeometry.SampleElevation(x, y, Map.Width, Map.Height, Map.Squares);
    internal bool HasExpiredRetirements => Playback.HasExpiredRetirements;
    internal MapScene PruneRetirements() => new(Map, Terrain, Season, State, _assets, _positionTime, this, Day, _projection);
    public MapPackage Map { get; }
    public TerrainRenderer Terrain { get; }
    public string Season { get; }
    public StrategySnapshot State { get; }
    public BattleMapFrame? MapFrame { get; private set; }
    public IReadOnlyDictionary<int, SettlementView> Settlements { get; private set; }
    public long PresentationRevision { get; private set; }
    private MapSceneProjection _projection;
    public MapBuilding[] Buildings { get; }
    public UnitOccluder[] Occluders { get; }
    public UnitVisual[] Units { get; }
    public IReadOnlyDictionary<int, MapAnimatedSprite[]> Animations { get; }
    private readonly IReadOnlyDictionary<int, MapAnimatedSprite[]>? _combatBuildingAnimations;
    public IEnumerable<MapAnimatedSprite> BuildingAnimations(int id, bool preload = false)
    {
        var baseline = Animations.GetValueOrDefault(id, []);
        if (_combatBuildingAnimations is null) return baseline;
        var combat = _combatBuildingAnimations.GetValueOrDefault(id, []);
        return preload ? baseline.Concat(combat).Distinct() : Day?.Elapsed >= TurnDayPresentation.DayDuration ? combat : baseline;
    }
    public IReadOnlyDictionary<string, MapAnimationClip> Clips { get; }
    public IReadOnlySet<string> HighlightableBuildingAssets { get; }
    private readonly IReadOnlyDictionary<string, San9.Content.Images.ImageAsset> _assets;
    private readonly Dictionary<(int X, int Y), int[]> _waterBuckets;
    private readonly Dictionary<string, Vector2> _clipSizes = [];

    public MapScene(MapPackage map, TerrainRenderer terrain, string season, StrategySnapshot state, IReadOnlyDictionary<string, San9.Content.Images.ImageAsset> assets, Func<double> positionTime, MapScene? previous = null, TurnDayPresentation? day = null,
        MapSceneProjection? projection = null)
    {
        Map = map; Terrain = terrain; Season = season; State = state; _assets = assets; _positionTime = positionTime;
        MapFrame = day?.MapFrame;
        Settlements = MapFrame?.Settlements ?? state.Settlements.ToDictionary(s => s.Id);
        Clips = previous is not null && ReferenceEquals(previous.Terrain, terrain) ? previous.Clips : FlagVisuals.Clips(map.Animations.Clips);
        if (previous is not null && ReferenceEquals(previous.Terrain, terrain)) _waterBuckets = previous._waterBuckets;
        else
        {
            var buckets = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < map.Animations.Water.Length; i++)
                foreach (var cell in Cells(Bounds(map.Animations.Water[i])))
                {
                    if (!buckets.TryGetValue(cell, out var entries)) buckets.Add(cell, entries = []);
                    entries.Add(i);
                }
            _waterBuckets = buckets.ToDictionary(p => p.Key, p => p.Value.ToArray());
        }
        _projection = projection ?? (day?.Plan is { } plan ? plan.Projection.ForDay(state, map, MapFrame!, day.After) :
            MapSceneProjection.Create(state, map, MapFrame, day?.After));
        if (day is not null)
        {
            _combatBuildingAnimations = _projection.CombatAnimations
                .GroupBy(s => s.BuildingId).ToDictionary(g => g.Key, g => g.ToArray());
        }
        _unitStates = _projection.Units;
        Buildings = _projection.Buildings;
        bool sameBuildings = previous is not null && ReferenceEquals(previous.State, state) && ReferenceEquals(previous.Buildings, Buildings);
        Occluders = sameBuildings ? previous!.Occluders : Buildings.Select(b => (Building: b, Area: state.SettlementGeographicArea(b.Id)))
            .Where(p => p.Area is not null).Select(p => UnitOccluder.FromGeographicArea(p.Area!.Value,
                p.Building.FixedType is 0 or 2 or 3 or 4 or 5 ? 2 : 1, p.Building.FixedType == 0)).ToArray();
        var compositions = map.Compositions.ToDictionary(c => c.Id);
        HighlightableBuildingAssets = sameBuildings ? previous!.HighlightableBuildingAssets : Buildings.SelectMany(b => b.Sprites.Zip(compositions[b.CompositionId].Parts)
            .Where(p => !p.Second.PaletteAlpha).Select(p => p.First.AssetId)).ToHashSet();
        Animations = _projection.Animations.GroupBy(s => s.BuildingId).ToDictionary(g => g.Key, g => g.ToArray());
        Day = day;
        PrepareMotionAssets(previous);
        Units = previous is not null && ReferenceEquals(previous.Map, map) && ReferenceEquals(previous._unitStates, _unitStates)
            ? previous.Units : _unitStates.Values.Select(s => UnitVisuals.Resolve(s, map.Units, Clips, elevationAt: ElevationAt)).ToArray();
        Playback = new(new(Map, State, _projection, _runtimeUnits, Clips, _assets, MapFrame), previous?.Playback, positionTime, Day);
    }
    public MapScene RefreshMapFrame()
    {
        if (Day is not { } day || MapFrame is null) throw new InvalidOperationException("No prepared day map frame.");
        var frame = day.MapFrame;
        if (ReferenceEquals(frame, MapFrame)) return this;
        var projection = _projection.WithFrame(State, Map, MapFrame, frame, day.After);
        if (!ReferenceEquals(projection.Buildings, Buildings) || !ReferenceEquals(projection.Animations, _projection.Animations) ||
            !ReferenceEquals(projection.CombatAnimations, _projection.CombatAnimations) || !ReferenceEquals(projection.Units, _unitStates) ||
            frame.Settlements.Values.Any(s => !Settlements.TryGetValue(s.Id, out var old) || old.IsWork != s.IsWork))
            return new(Map, Terrain, Season, State, _assets, _positionTime, this, Day, projection);

        // Numeric feedback changes annotations; unchanged geometry keeps its resource leases and member playback.
        _projection = projection; MapFrame = frame; Settlements = frame.Settlements;
        Playback.UpdateMapFrame(frame);
        PresentationRevision++;
        return this;
    }
    public Rect2 Bounds(MapSprite sprite)
    {
        var asset = _assets[sprite.AssetId];
        return new(sprite.X, sprite.Y, asset.Width, asset.Height);
    }
    public string[] Frames(string clipId)
    {
        var clip = Clips[clipId];
        return clip.SeasonFrames.GetValueOrDefault(Season, clip.Frames);
    }
    public Rect2 Bounds(MapAnimatedSprite sprite)
    {
        if (!_clipSizes.TryGetValue(sprite.ClipId, out var size))
        {
            foreach (string id in Frames(sprite.ClipId))
            {
                var asset = _assets[id];
                size = size.Max(new Vector2(asset.Width, asset.Height));
            }
            _clipSizes.Add(sprite.ClipId, size);
        }
        return new(new(sprite.X, sprite.Y), size);
    }
    public Vector2 Anchor(MapBuilding building)
    {
        var p = BuildingInfoGeometry.Anchor(building.X, building.Y, building.FixedType,
            Map.Squares[building.Y * Map.Width + building.X].Elevation, Map.Height);
        return new(p.X, p.Y);
    }
    public Rect2 AnnotationBounds(MapBuilding building) =>
        new(Anchor(building), Settlements[building.Id].IsWork ? new(76, 33) : new(116, 55));
    public bool Intersects(MapBuilding building, Rect2 bounds) =>
        building.Sprites.Any(s => bounds.Intersects(Bounds(s))) ||
        BuildingAnimations(building.Id, true).Any(s => bounds.Intersects(Bounds(s))) ||
        bounds.Intersects(AnnotationBounds(building));
    public bool Intersects(UnitVisual unit, Rect2 bounds) =>
        Day is not null || Playback.HasHistory ? Playback.MotionBounds(unit).Intersects(bounds) :
        unit.Animations.Any(s => bounds.Intersects(Bounds(s))) ||
        unit.MovementVision is { } vision && bounds.Intersects(new Rect2(
            (float)(vision.X - vision.HalfWidth), (float)(vision.Y - vision.HalfHeight),
            (float)(2 * vision.HalfWidth), (float)(2 * vision.HalfHeight))) ||
        bounds.Intersects(new Rect2(unit.LabelX, unit.LabelY, 76, 47));
    public MapSceneRegion Select(Rect2 bounds, bool boundaries)
    {
        var buildings = Buildings.Where(b => Intersects(b, bounds)).ToArray();
        return new(this, bounds, buildings,
            Units.Where(u => Intersects(u, bounds)).ToArray(),
            Map.Bridges.Where(s => bounds.Intersects(Bounds(s))).ToArray(),
            boundaries ? Map.Boundaries.Where(s => bounds.Intersects(Bounds(s))).ToArray() : [],
            Map.Clouds.Where(s => bounds.Intersects(Bounds(s))).ToArray(),
            Cells(bounds).Where(_waterBuckets.ContainsKey).SelectMany(k => _waterBuckets[k]).Distinct().Order()
                .Select(i => Map.Animations.Water[i]).Where(s => bounds.Intersects(Bounds(s))).ToArray());
    }
    private static IEnumerable<(int X, int Y)> Cells(Rect2 rect)
    {
        for (int y = (int)Math.Floor(rect.Position.Y / 512); y < Math.Ceiling(rect.End.Y / 512); y++)
        for (int x = (int)Math.Floor(rect.Position.X / 512); x < Math.Ceiling(rect.End.X / 512); x++) yield return (x, y);
    }
}

internal sealed record MapSceneRegion(MapScene Scene, Rect2 Bounds, MapBuilding[] Buildings, UnitVisual[] Units,
    MapSprite[] Bridges, MapSprite[] Boundaries, MapSprite[] Clouds, MapAnimatedSprite[] Water)
{
    private readonly record struct DrawCommand(double Depth, int Order, string? Asset, Vector2 Position,
        MapObjectTarget? Target = null, MapBlendMode Blend = MapBlendMode.Alpha, bool Highlight = false, double Opacity = 1,
        MapVisionOverlay? Vision = null);
    // Scratch belongs to this camera region; immutable scene inputs can still be shared by other cameras.
    private readonly List<DrawCommand> _draws = [];
    private readonly List<(string Asset, Vector2 Position, double Opacity)> _outlines = [];
    private readonly (long Body, MapVisionOverlay? Vision)[] _unitRevisions =
        Enumerable.Repeat((Body: -1L, Vision: (MapVisionOverlay?)null), Units.Length).ToArray();
    private long _unitRevision;
    public long UnitAnimationRevision(Rect2 viewport)
    {
        Scene.Playback.AdvanceUnitPlayback();
        bool changed = false;
        for (int i = 0; i < Units.Length; i++)
        {
            var revision = Scene.Playback.UnitAnimationRevision(Units[i], viewport);
            changed |= _unitRevisions[i] != revision;
            _unitRevisions[i] = revision;
        }
        if (changed) _unitRevision++;
        return _unitRevision;
    }
    public IEnumerable<MapAnimatedSprite> ObjectAnimations => Buildings
        .SelectMany(b => Scene.BuildingAnimations(b.Id, true))
        .Where(s => Bounds.Intersects(Scene.Bounds(s)))
        .Concat(Units.SelectMany(u => u.Animations));
    public IEnumerable<string> Assets => AssetsFor(Bounds);

    // Moving the camera needs only the visible dependencies, not a second drawable region.
    public HashSet<string> AssetsFor(Rect2 bounds)
    {
        HashSet<string> assets = ["cloud-fill"];
        assets.UnionWith(Scene.Playback.RetirementAssets);
        void Include(MapSprite[] sprites)
        {
            foreach (var sprite in sprites)
                if (!assets.Contains(sprite.AssetId) && bounds.Intersects(Scene.Bounds(sprite)))
                    assets.Add(sprite.AssetId);
        }
        Include(Bridges);
        Include(Boundaries);
        Include(Clouds);

        HashSet<string> clips = [];
        foreach (var sprite in Water)
            if (!clips.Contains(sprite.ClipId) && bounds.Intersects(Scene.Bounds(sprite)))
                clips.Add(sprite.ClipId);
        foreach (var building in Buildings)
        {
            if (bounds != Bounds && !Scene.Intersects(building, bounds)) continue;
            Include(building.Sprites);
            foreach (var sprite in Scene.BuildingAnimations(building.Id, true))
                if (bounds.Intersects(Scene.Bounds(sprite))) clips.Add(sprite.ClipId);
            // Hover cards also use the autumn flag even when only the label is visible.
            if (!Scene.Animations.TryGetValue(building.Id, out var animations)) continue;
            foreach (var sprite in animations)
                if (sprite.ClipId.StartsWith("flag-", StringComparison.Ordinal) &&
                    Scene.Clips[sprite.ClipId].SeasonFrames.TryGetValue("autumn", out var frames) && frames.Length > 2)
                    assets.Add(frames[2]);
        }
        var units = bounds == Bounds ? Units : Units.Where(unit => Scene.Intersects(unit, bounds)).ToArray();
        foreach (var unit in units)
            foreach (var sprite in unit.Animations) clips.Add(sprite.ClipId);
        foreach (string clip in clips) assets.UnionWith(Scene.Frames(clip));
        assets.UnionWith(Scene.MotionAssets(units, bounds));
        return assets;
    }

    public void Objects(double time, Action<string, Vector2, MapObjectTarget?, MapBlendMode, bool, double> emit,
        Action? groundOverlay = null, (double Depth, Action Draw)? objectOverlay = null,
        Action<string, Vector2, double>? outline = null, Rect2? viewport = null,
        Action<MapVisionOverlay>? visionOverlay = null)
    {
        foreach (var s in Bridges.Concat(Boundaries)) emit(s.AssetId, new(s.X, s.Y), null, MapBlendMode.Alpha, false, 1);
        groundOverlay?.Invoke();
        _draws.Clear(); _outlines.Clear();
        void Animated(MapAnimatedSprite sprite, MapObjectTarget? target, double clock, bool highlight)
        {
            var clip = Scene.Clips[sprite.ClipId];
            string asset = sprite.Frame is int frame ? clip.SeasonFrames.GetValueOrDefault(Scene.Season, clip.Frames)[frame] :
                MapAnimationClock.Asset(clip, Scene.Season, clock, sprite.Phase);
            var position = new Vector2(sprite.X, sprite.Y);
            _draws.Add(new(sprite.Depth, _draws.Count, asset, position, target, clip.BlendMode, highlight, sprite.Opacity));
            if (sprite.IsBody && UnitOcclusion.IsOccluded(sprite.GroundX, sprite.GroundY, Scene.Occluders, Scene.Map.Width, Scene.Map.Height)) _outlines.Add((asset, position, sprite.Opacity));
        }
        foreach (var building in Buildings)
        {
            foreach (var sprite in building.Sprites)
                _draws.Add(new(sprite.Depth, _draws.Count, sprite.AssetId, new(sprite.X, sprite.Y), new(building.Id, false),
                    MapBlendMode.Alpha, Scene.HighlightableBuildingAssets.Contains(sprite.AssetId)));
            foreach (var sprite in Scene.BuildingAnimations(building.Id)) Animated(sprite, null, time, false);
        }
        foreach (var unit in Units.Where(u => Scene.Playback.IsUnitVisible(u, viewport ?? Bounds)).Select(Scene.Playback.Sample))
        {
            if (unit.MovementVision is { } vision)
                _draws.Add(new(vision.Depth, _draws.Count, null, default, Vision: vision));
            foreach (var sprite in unit.Animations)
            {
                double clock = time;
                if (sprite.IsBody && unit.AttackMilliseconds is { } attackTime) clock = attackTime;
                Animated(sprite, new(unit.Id, true), clock, sprite.IsBody);
            }
        }
        foreach (var sprite in Scene.Playback.RetiringSprites) Animated(sprite, null, time, false);
        if (objectOverlay is {} overlay) _draws.Add(new(16 * overlay.Depth + 128 + 30000, _draws.Count, null, default));
        foreach (var projectile in Scene.Playback.Projectiles(viewport ?? Bounds))
            _draws.Add(new(projectile.Depth, _draws.Count, projectile.AssetId, new((float)projectile.X, (float)projectile.Y)));
        bool outlined = false;
        void Outlines()
        {
            foreach (var item in _outlines) outline?.Invoke(item.Asset, item.Position, item.Opacity);
            outlined = true;
        }
        _draws.Sort(static (a, b) => a.Depth == b.Depth ? a.Order.CompareTo(b.Order) : a.Depth.CompareTo(b.Depth));
        foreach (var draw in _draws)
        {
            if (!outlined && draw.Depth >= 40000) Outlines();
            if (draw.Vision is { } vision) visionOverlay?.Invoke(vision);
            else if (draw.Asset is { } asset) emit(asset, draw.Position, draw.Target, draw.Blend, draw.Highlight, draw.Opacity);
            else objectOverlay!.Value.Draw();
        }
        if (!outlined) Outlines();
        foreach (var s in Clouds) emit(s.AssetId, new(s.X, s.Y), null, MapBlendMode.Alpha, false, 1);
    }

}

public readonly record struct MapObjectTarget(int Id, bool IsUnit);
