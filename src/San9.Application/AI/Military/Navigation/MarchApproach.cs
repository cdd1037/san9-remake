using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Offense;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Navigation;

internal sealed class MarchApproach(CorpsForces forces, MilitaryNavigation navigation, MarchRiskEvaluator risks,
    BattlefieldAssessment battlefield, FormationPlanner formations)
{
    internal long ApproachingCover(int site, long deadline)
    {
        // Attackers in contact have already reduced the battery's free garrison.
        if (deadline <= 0 || forces.GetSettlement(site) is not { } target) return 0;
        long soldiers = 0;
        foreach (var unit in forces.World.Units)
            if (Active(unit) && unit.ContactTarget is null &&
                unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == site &&
                battlefield.PartnersAgainst(target, unit.OwnerId) && navigation.ArrivesWithin(unit, order, (int)Math.Min(int.MaxValue, deadline)))
                soldiers += unit.Soldiers;
        return soldiers;
    }

    internal long MarchCredit(SettlementState source, SettlementState target, long soldiers, int days, bool directed)
    {
        long normal = PreferredDays(target);
        long extra = Math.Max(0, days - normal) / ReinforcementWindow * ReinforcementWindow;
        if (extra == 0) return soldiers;
        if (directed || forces.Geography.Borders(source.Id, target.Id)) normal *= 2;
        return soldiers * normal / (normal + extra);
    }

    internal SettlementState? AttackTargetAlongRoute(SettlementState source, SettlementState target, out ImmutableArray<int> regions)
    {
        regions = [];
        bool ConstructionConflict(int region) => forces.World.Units.Any(u => forces.Direct(u) && Active(u) && u.EffectiveOrder is
            { Kind: MilitaryOrderKind.Construct, Construction: { } construction } && construction.RegionId == region);
        if (ConstructionConflict(target.Id)) return null;
        if (formations.AttackFormation(source.Id) is not { } pair || !forces.Rules.TryPlace(source, out _)) return null;
        var path = navigation.Connection(source, target, forces.Rules.Travel(pair.Land, pair.Naval));
        if (path.Status != RouteReachability.Reachable) return null;
        var encountered = ImmutableArray.CreateBuilder<int>();
        var visited = new HashSet<int>();
        var geography = forces.Geography;
        foreach (var cell in path.Cells)
        {
            if (forces.Rules.RegionAt(MapCoordinates.Center(cell)) is int region && visited.Add(region)) encountered.Add(region);
            if (geography.BuildingAt(cell) is not int id || id == source.Id ||
                forces.GetSettlement(id) is not { } building || navigation.Obstacle(building)) continue;
            if (ConstructionConflict(building.Id)) return null;
            if (building.OwnerId is int owner && forces.StrategicOpponent(owner))
            {
                regions = encountered.ToImmutable();
                return building;
            }
        }
        regions = encountered.ToImmutable();
        return target;
    }

    internal AttackSource? Approach(AttackOrigin origin, SettlementState target, SettlementState? intervening)
    {
        var commander = origin.Officers[0];
        var (land, ship) = origin.Formations;
        uint soldiers = (uint)Math.Min(origin.Potential, forces.Capacity(commander));
        int skill = forces.Ability(commander).Leadership;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        AttackSource? best = null;
        if (intervening is null)
        {
            if (navigation.RouteFrom(origin.Place, land, ship, order, forces.Policies(), soldiers) is not { HostileBuilding: false } direct)
                return null;
            var exposure = risks.AssessMarch(origin.Place, target.Id, direct, land, ship, soldiers, skill);
            best = new(origin, direct.Days, exposure);
            if (forces.Force.IsBarbarian || exposure is null ||
                exposure.Opposition < soldiers / 2 && exposure.Loss < soldiers / 4) return best;
            intervening = exposure.Strongest?.Battery.Site;
            if (intervening is { Kind: SettlementKind.City } && target.Kind == SettlementKind.Facility &&
                intervening.Soldiers <= target.Soldiers) return best;
        }
        if (forces.Force.IsBarbarian) return best;

        // Pick the most consequential obstruction. Trying both sides of one obstruction
        // bounds extra work without imposing an arbitrary range cutoff on the campaign.
        if (Obstruction(intervening, best?.Risk) is not { } danger) return best;
        var travel = forces.Rules.Travel(land, ship, soldiers);
        var start = forces.Rules.SettlementArea(origin.Place);
        var end = forces.Rules.SettlementArea(target);
        foreach (var point in Flanks(start.Position, end.Position, danger.Area, danger.Reach, travel))
        {
            var body = travel.AreaAt(point);
            long optimistic = (long)travel.OptimisticDays(start, body) + travel.OptimisticDays(body, end);
            if (best is not null && TimelyStrength(soldiers, optimistic) <= best.Value(soldiers)) continue;
            if (navigation.Via(origin.Place, land, ship, order, soldiers, point) is not { } path) continue;
            var alternative = risks.AssessMarch(origin.Place, target.Id, path, land, ship, soldiers, skill);
            var proposal = new AttackSource(origin, path.Days, alternative, point);
            if (best is not null && (proposal.Value(soldiers) <= best.Value(soldiers) ||
                (alternative?.Opposition ?? 0) >= (best.Risk?.Opposition ?? 0) &&
                (alternative?.Loss ?? 0) >= (best.Risk?.Loss ?? 0))) continue;
            best = proposal;
        }
        return best;
    }

    internal (MapOccupancy Area, int Reach)? Obstruction(SettlementState? site, MarchRisk? risk)
    {
        if (site is not null)
            return (forces.Rules.SettlementArea(site), forces.Rules.FacilityAttack(site).Attack?.Range ?? 0);
        if (risk is { Interceptors.Count: > 0 } &&
            forces.GetUnit(risk.Interceptors.MaxBy(p => p.Value.Troops).Key) is { } enemy)
            return (new(enemy.Position, forces.Rules.UnitFootprint(enemy)), forces.Rules.Formation(enemy).Attack?.Range ?? 0);
        return null;
    }

    internal IEnumerable<WorldPosition> Flanks(WorldPosition start, WorldPosition end,
        MapOccupancy danger, int range, UnitTravel travel)
    {
        bool across = Math.Abs(start.X - end.X) >= Math.Abs(start.Y - end.Y);
        long near = across ? danger.Top : danger.Left;
        long far = across ? danger.Bottom : danger.Right;
        long along = across ? danger.Position.X : danger.Position.Y;
        long half = (across ? travel.Shape.Height : travel.Shape.Width) / 2;
        long gap = range + half + MapCoordinates.UnitsPerCell;
        // Leave clearance on the incoming and outgoing diagonals, then snap to a cell.
        long margin = Math.Max(gap, (across ? danger.Footprint.Width : danger.Footprint.Height) / 2 + range);
        foreach (long side in new[] { near - gap - margin, far - 1 + gap + margin })
        {
            long x = across ? along : side, y = across ? side : along;
            if (x < 0 || y < 0 || x >= travel.Map.FineWidth || y >= travel.Map.FineHeight) continue;
            var cell = MapCoordinates.Cell(new((int)x, (int)y));
            var via = MapCoordinates.Center(cell);
            if (forces.Geography.BuildingAt(cell) is not null || travel.AreaAt(via).IntersectsExpanded(danger, range) ||
                travel.Map.PassageCost(via, travel.Shape, travel.Mode, []) is null) continue;
            yield return via;
        }
    }
}
