using San9.Application.Presentation;
using San9.Content.Maps;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Prepared once before playback; camera preparation never modifies this plan.</summary>
public sealed class MapDayPlan
{
    internal Dictionary<int, MapUnitMotion> Motions => _motions;
    public IReadOnlyList<MapAttackMotion> Attacks => _attacks;
    private readonly Dictionary<MapAttackMotion, (double Duration, double Blocking)> _bodies = [];
    public double BodyDuration(MapAttackMotion attack) => _bodies[attack].Duration;
    public bool AdmitMapTarget(BattleObjectContext target, MapPresentationBounds viewport) =>
        AdmittedMapTargetOrigin(target, viewport) is not null;
    private MapMotionPoint? AdmittedMapTargetOrigin(BattleObjectContext target, MapPresentationBounds viewport) =>
        MapFeedbackOrigin(target) is { } origin && viewport.ContainsBody(origin) ? origin : null;
    public bool AdmitMapEffect(BattleObjectContext target, BattleSprite sprite, ImageAsset asset, MapPresentationBounds viewport)
    {
        if (AdmittedMapTargetOrigin(target, viewport) is not { } origin) return false;
        double width = asset.Width / (double)sprite.Columns;
        double left = origin.X + sprite.OffsetX - (sprite.Centered ? width / 2 : 0);
        double top = origin.Y + sprite.OffsetY;
        return viewport.Intersects(left, top, left + width, top + asset.Height, 192, 96);
    }
    public bool AdmitMapNumber(BattleMapNumberCue cue, BattleMapNumberDefinition definition, MapPresentationBounds viewport)
    {
        if (MapFeedbackOrigin(cue.Target) is not { } origin ||
            BattleMapNumberPlayback.Sample(definition, cue.Amount, 0) is not { } frame) return false;
        double left = origin.X + frame.X, top = origin.Y + frame.Y;
        return viewport.Intersects(left, top, left + frame.Text.Length * definition.GlyphWidth, top + definition.GlyphHeight, 192, 96);
    }
    private MapMotionPoint? MapFeedbackOrigin(BattleObjectContext target)
    {
        if (!target.IsSettlement && target.IsGarrison) return null;
        var position = target.Position ?? (target.ServicePlaceId is int servicePlace && Settlements.TryGetValue(servicePlace, out var place)
            ? MapCoordinates.Center(new(place.X, place.Y)) : (WorldPosition?)null);
        return position is { } point ? Project(point.X, point.Y) : null;
    }
    public MapAttackAdmission Admit(MapAttackMotion attack, MapPresentationBounds viewport)
    {
        bool body = !attack.SourceIsSettlement && viewport.ContainsBody(attack.BodyPosition);
        // Unit shots require an attached emitting body; facilities can emit across the viewport edge.
        var shots = attack.Projectile == MapProjectileKind.None || !attack.SourceIsSettlement && !body ? [] :
            Enumerable.Range(0, MapProjectiles.ShotCount(attack)).Where(i => MapProjectiles.IsVisible(attack, i, viewport)).ToHashSet();
        double impact = attack.Projectile != MapProjectileKind.None && Map.Units.Projectiles[attack.Projectile].Impact is {} effect
            ? Clips[effect.ClipId].Frames.Length * Clips[effect.ClipId].FrameMilliseconds / 1000.0 : 0;
        double projectileBlocking = shots.Select(i => MapProjectiles.Duration(attack, i) / 1000 + impact).DefaultIfEmpty(0).Max();
        return new(body, shots, body ? _bodies[attack].Blocking : 0, projectileBlocking);
    }
    private readonly MapPackage Map;
    private readonly StrategySnapshot State;
    private readonly IReadOnlyList<DomainEvent> _events;
    private readonly IReadOnlyDictionary<int, SettlementView> Settlements;
    private readonly MapBuilding[] Buildings;
    private readonly Dictionary<int, UnitVisualState> _units;
    private readonly IReadOnlyDictionary<string, MapAnimationClip> Clips;
    private readonly IReadOnlyDictionary<string, ImageAsset> Assets;
    private Dictionary<int, MapUnitMotion> _motions = [];
    private MapAttackMotion[] _attacks = [];
    internal MapSceneProjection Projection { get; }
    public MapDayPlan(MapPackage map, StrategySnapshot state, IReadOnlyList<DomainEvent> events)
        : this(map, state, events, MapSceneProjection.Create(state, map)) { }
    internal MapDayPlan(MapPackage map, StrategySnapshot state, IReadOnlyList<DomainEvent> events, MapSceneProjection projection)
    {
        Map = map; State = state; _events = events;
        Settlements = state.Settlements.ToDictionary(s => s.Id);
        Projection = projection;
        Buildings = projection.Buildings; _units = projection.Units;
        Clips = FlagVisuals.Clips(map.Animations.Clips);
        Assets = map.Assets.ToDictionary(a => a.Id);
        Prepare();
    }
    private MapMotionPoint Project(double x, double y)
    {
        double cx = (x - MapCoordinates.UnitsPerCell / 2) / MapCoordinates.UnitsPerCell;
        double cy = (y - MapCoordinates.UnitsPerCell / 2) / MapCoordinates.UnitsPerCell;
        int cellX = Math.Clamp((int)x / MapCoordinates.UnitsPerCell, 0, Map.Width - 1);
        int cellY = Math.Clamp((int)y / MapCoordinates.UnitsPerCell, 0, Map.Height - 1);
        return new((float)(32 * (cx + Map.Height - cy) + 96),
            (float)(16 * (cx + cy + 1) + 112 - 10 * (Map.Squares[cellY * Map.Width + cellX].Elevation - 1)));
    }
    private WorldPosition? Position(int id, bool settlement, int factIndex = int.MaxValue)
    {
        if (settlement) return Settlements.TryGetValue(id, out var s) ? MapCoordinates.Center(new(s.X, s.Y)) : null;
        var displaced = _events.Take(factIndex).OfType<UnitDisplacedEvent>().LastOrDefault(e => e.UnitId == id);
        return displaced?.To ?? (_motions.TryGetValue(id, out var motion) ? motion.Points.LastOrDefault() : State.World.Units.FirstOrDefault(u => u.Id == id)?.Position);
    }
    private MapUnitLayout AttackLayout(UnitVisualState state, WorldPosition position)
    {
        var runtime = State.World.Units.Single(u => u.Id == state.Id) with { Position = position };
        var formation = Map.Units.Formations.Single(f => f.FormationId == State.FormationId(runtime));
        return formation.Layouts.Where(l => l.MinimumSoldiers <= state.BodySoldiers).MaxBy(l => l.MinimumSoldiers)!;
    }
    private MapUnitBody AttackBody(UnitVisualState state, MapUnitMember member)
    {
        var body = Map.Units.Bodies.Single(b => b.Id == member.BodyId);
        return state.UsesImperialAppearance && body.ImperialBodyId is {} imperial
            ? Map.Units.Bodies.Single(b => b.Id == imperial) : body;
    }
    private MapMotionPoint[] VolleyOrigins(UnitVisualState unit, MapUnitLayout layout, MapUnitBody body,
        MapUnitAttack attack, int direction, MapMotionPoint ground)
    {
        if (attack.Projectile == MapProjectileKind.Stone)
            return Enumerable.Repeat(ground with { Y = ground.Y - 36 }, attack.VolleySize).ToArray();

        // A guard may supply an arrow origin without performing the main body's action.
        MapUnitMember[] leaders = body.FiresFromPrimaryBody ? [layout.Members[0]] :
            layout.Members.GroupBy(m => m.Group).OrderBy(g => g.Key).Select(g => g.MinBy(m => m.Index)!).ToArray();
        return Enumerable.Range(0, attack.VolleySize).Select(i =>
        {
            var member = leaders[i % leaders.Length];
            var memberBody = AttackBody(unit, member);
            var selected = UnitVisuals.SelectAction(attack, unit.Id, layout.Members[0], member);
            string clip = (selected?.DirectionClips ?? memberBody.DirectionClips)[direction];
            var image = Assets[Clips[clip].Frames[0]];
            return new MapMotionPoint(ground.X + member.X - memberBody.AnchorX + image.Width / 2,
                ground.Y + member.Y - memberBody.AnchorY + image.Height / 2);
        }).ToArray();
    }
    private void Prepare()
    {
        _motions = _events.OfType<UnitMovedEvent>().Where(e => e.From != e.To).GroupBy(e => e.UnitId)
            .ToDictionary(g => g.Key, g => new MapUnitMotion(g));
        List<MapAttackMotion> attacks = [];
        foreach (var (fact, factIndex) in _events.Select((e, i) => (e, i)))
        {
            if (fact is not BattleDamageEvent { TacticId: null, IsTacticExchange: false, ContinuesSiege: false } hit ||
                !hit.IsSiegeStrike && hit.SoldierLoss == 0 && hit.DurabilityLoss == 0 && hit.MoraleLoss == 0) continue;
            bool targetSettlement = hit.SettlementId is not null;
            int targetId = hit.TargetUnitId ?? hit.SettlementId!.Value;
            if (Position(hit.AttackerId, hit.AttackerIsSettlement, factIndex) is not {} from || Position(targetId, targetSettlement, factIndex) is not {} to) continue;
            var source = Project(from.X, from.Y); var target = Project(to.X, to.Y);
            var bodyPosition = source;
            int direction = UnitVisuals.AttackDirection(source, target);
            MapUnitAttack? recipe = null;
            MapUnitLayout? layout = null;
            var kind = MapProjectileKind.None;
            MapMotionPoint[] path = [];
            MapMotionPoint[] origins = [];
            var action = UnitVisualAction.Melee;
            if (hit.AttackerIsSettlement)
            {
                var facility = Settlements[hit.AttackerId];
                action = UnitVisualAction.Ranged;
                if (facility.UsesRockfallPower || facility.Reprisal is not null)
                {
                    kind = MapProjectileKind.Rockfall;
                    source = new(source.X + 1, source.Y - 9);
                    var route = State.FacilityRockfallPath(hit.AttackerId, to);
                    // An empty route still rolls directly to the target on the ground.
                    if (route.Count > 0) path = [source, .. route.Select(c =>
                    {
                        var p = MapCoordinates.Center(c);
                        return Project(p.X, p.Y);
                    }), target];
                }
                else
                {
                    kind = MapProjectileKind.Arrow;
                    source = source with { Y = source.Y - 36 };
                    if (Buildings.FirstOrDefault(b => b.Id == hit.AttackerId) is {} building)
                    {
                        var composition = Map.Compositions.Single(c => c.Id == building.CompositionId);
                        if (composition.ArrowOrigins.Length > 0)
                            origins = composition.ArrowOrigins[direction]
                                .Select(p => new MapMotionPoint(bodyPosition.X + p.X, bodyPosition.Y + p.Y)).ToArray();
                    }
                }
            }
            else if (_units.TryGetValue(hit.AttackerId, out var unit))
            {
                layout = AttackLayout(unit, from);
                var primary = layout.Members[0];
                var body = AttackBody(unit, primary);
                var sourceArea = State.BattleArea(hit.AttackerId, false, from);
                var targetArea = State.BattleArea(targetId, targetSettlement, to);
                bool ranged = sourceArea is {} a && targetArea is {} b && !a.IntersectsExpanded(b, MapCoordinates.UnitsPerCell);
                action = ranged ? UnitVisualAction.Ranged : UnitVisualAction.Melee;
                recipe = UnitVisuals.Attack(body, action);
                if (recipe is null) continue;
                kind = recipe.Projectile;
                if (kind != MapProjectileKind.None)
                {
                    origins = VolleyOrigins(unit, layout, body, recipe, direction, source);
                    source = origins[0];
                }
            }
            else continue;
            var motion = new MapAttackMotion(hit.AttackerId, hit.AttackerIsSettlement, targetId, targetSettlement,
                source.X, source.Y, target.X, target.Y, direction, action, kind)
            {
                Path = path, Origins = origins, FactIndex = factIndex, DayNumber = State.World.Clock.DayNumber,
                BodyPosition = bodyPosition
            };
            double duration = 0, blocking = 0;
            if (recipe is not null && layout is not null)
            {
                int seed = motion.VisualSeed;
                var timing = recipe.Timings[unchecked((uint)seed) % (uint)recipe.Timings.Length];
                motion = motion with
                {
                    BodyDelayMilliseconds = timing.BodyDelayMilliseconds,
                    ProjectileDelayMilliseconds = timing.ProjectileDelayMilliseconds,
                    ShotSpacingMilliseconds = recipe.ShotSpacingMilliseconds
                };
                foreach (var member in layout.Members)
                {
                    var selected = UnitVisuals.SelectAction(recipe, motion.SourceId, layout.Members[0], member);
                    if (selected is null) continue;
                    var clip = Clips[selected.DirectionClips[direction]];
                    var cycle = MapAttackCycle.For(seed, member, action, kind, clip);
                    double end = (timing.BodyDelayMilliseconds + cycle.End) / 1000;
                    duration = Math.Max(duration, end);
                    if (selected.BlocksDayProgress) blocking = Math.Max(blocking, end);
                }
            }
            attacks.Add(motion);
            _bodies.Add(motion, (duration, blocking));
        }
        _attacks = attacks.ToArray();
    }
}

public sealed record MapAttackAdmission(bool Body, IReadOnlySet<int> Shots, double BodyBlockingDuration, double ProjectileBlockingDuration)
{
    public double BlockingDuration => Math.Max(BodyBlockingDuration, ProjectileBlockingDuration);
}
