using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // The public order has one waypoint. Reuse the ordinary deployment, movement
    // and attack queries for both legs, including the final formation check.
    private Route? Via(SettlementState home, int land, int? ship, MilitaryOrder order, uint soldiers, WorldPosition via)
    {
        if (Departure(home, land, ship, Policies(), soldiers) is not { } unit) return null;
        return RouteVia(unit, order, via) is { HostileBuilding: false, Obstacle: false } path ? path : null;
    }

    private Route? RouteVia(UnitState unit, MilitaryOrder order, WorldPosition via, int? moving = null)
    {
        if (RouteTo(unit, new(MilitaryOrderKind.Move, via, null), moving) is not { } first ||
            RouteTo(unit with { Position = via }, order, moving) is not { } last) return null;
        var cells = first.Cells;
        if (!last.Cells.IsDefaultOrEmpty)
            cells = cells.AddRange(!cells.IsDefaultOrEmpty && cells[^1] == last.Cells[0] ? last.Cells[1..] : last.Cells);
        return InspectRoute(Owner, order, cells, checked(first.Days + last.Days));
    }

    private AttackSource? Approach(AttackOrigin origin, SettlementState target, SettlementState? intervening)
    {
        var commander = origin.Officers[0];
        var (land, ship) = origin.Formations;
        uint soldiers = (uint)Math.Min(origin.Potential, Capacity(commander));
        int skill = Ability(commander).Leadership;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        AttackSource? best = null;
        if (intervening is null)
        {
            if (RouteFrom(origin.Place, land, ship, order, Policies(), soldiers) is not { HostileBuilding: false } direct)
                return null;
            var exposure = AssessMarch(origin.Place, target.Id, direct, land, ship, soldiers, skill);
            best = new(origin, direct.Days, exposure);
            if (Force.IsBarbarian || exposure is null ||
                exposure.Opposition < soldiers / 2 && exposure.Loss < soldiers / 4) return best;
            intervening = exposure.Strongest?.Battery.Site;
            if (intervening is { Kind: SettlementKind.City } && target.Kind == SettlementKind.Facility &&
                intervening.Soldiers <= target.Soldiers) return best;
        }
        if (Force.IsBarbarian) return best;

        // Pick the most consequential obstruction. Trying both sides of one obstruction
        // bounds extra work without imposing an arbitrary range cutoff on the campaign.
        if (Obstruction(intervening, best?.Risk) is not { } danger) return best;
        var travel = rules.Travel(land, ship, soldiers);
        var start = rules.SettlementArea(origin.Place);
        var end = rules.SettlementArea(target);
        foreach (var point in Flanks(start.Position, end.Position, danger.Area, danger.Reach, travel))
        {
            var body = travel.AreaAt(point);
            long optimistic = (long)travel.OptimisticDays(start, body) + travel.OptimisticDays(body, end);
            if (best is not null && TimelyStrength(soldiers, optimistic) <= best.Value(soldiers)) continue;
            if (Via(origin.Place, land, ship, order, soldiers, point) is not { } path) continue;
            var alternative = AssessMarch(origin.Place, target.Id, path, land, ship, soldiers, skill);
            var proposal = new AttackSource(origin, path.Days, alternative, point);
            if (best is not null && (proposal.Value(soldiers) <= best.Value(soldiers) ||
                (alternative?.Opposition ?? 0) >= (best.Risk?.Opposition ?? 0) &&
                (alternative?.Loss ?? 0) >= (best.Risk?.Loss ?? 0))) continue;
            best = proposal;
        }
        return best;
    }

    private (MapOccupancy Area, int Reach)? Obstruction(SettlementState? site, MarchRisk? risk)
    {
        if (site is not null)
            return (rules.SettlementArea(site), rules.FacilityAttack(site).Attack?.Range ?? 0);
        if (risk is { Interceptors.Count: > 0 } &&
            engine.GetUnit(risk.Interceptors.MaxBy(p => p.Value.Troops).Key) is { } enemy)
            return (new(enemy.Position, rules.UnitFootprint(enemy)), rules.Formation(enemy).Attack?.Range ?? 0);
        return null;
    }

    private IEnumerable<WorldPosition> Flanks(WorldPosition start, WorldPosition end,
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
            if (Geography.BuildingAt(cell) is not null || travel.AreaAt(via).IntersectsExpanded(danger, range) ||
                travel.Map.PassageCost(via, travel.Shape, travel.Mode, []) is null) continue;
            yield return via;
        }
    }
}
