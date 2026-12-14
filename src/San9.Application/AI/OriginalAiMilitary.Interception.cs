using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Only consider a second group for a dangerous machine. Compare ordinary damage instead
    // of treating the number of troops already assigned as a promise to defeat the target.
    private long FocusSupport(SettlementState home, UnitState enemy, long covered)
    {
        if (covered >= enemy.Soldiers * 2L || rules.CombatFormation(enemy) is not { } defense) return 0;
        UnitState? first = null;
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != Owner || !Active(unit) ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } || id != enemy.Id) continue;
            if (first is not null) return 0;
            first = unit;
        }
        if (first is null || rules.CombatFormation(first) is not { } formation ||
            CommandersAt(home.Id).FirstOrDefault() is not { } commander) return 0;
        var victim = FieldStrength(enemy);
        long damage = CombatMath.TroopDamage(FieldStrength(first), victim, formation, defense, false, 0);
        int deadline = Math.Min(ReinforcementWindow, Forecast(home).FallDays);
        if (damage * deadline >= enemy.Soldiers) return 0;
        long extra = Math.Min(Math.Min(25000, Capacity(commander)), home.Soldiers - SortieReserve(home, false));
        if (extra < 8000) return 0;
        extra = Math.Min(extra, Math.Max(8000, enemy.Soldiers));
        long support = CombatMath.TroopDamage(new((uint)extra, home.Morale, Ability(commander).Leadership, 1, 10),
            victim, formation, defense, false, 0);
        // Finish in time or at least halve the estimated time under fire.
        if (support == 0 || support < damage && (damage + support) * deadline < enemy.Soldiers) return 0;
        return extra;
    }

    private DeployUnitCommand ForwardIntercept(SettlementState home, UnitState enemy, DeployUnitCommand command)
    {
        if (enemy.ActiveWaypoint is not null ||
            enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
            order.SettlementId != home.Id || RouteTo(enemy, order, enemy.Id) is not { Days: >= 5, CellCount: >= 5 } path ||
            FirstFireDays(home, enemy, path.Days + enemy.DepartureDaysRemaining) < 5) return command;
        var travel = rules.Travel(command.FormationId, command.NavalFormationId, command.Soldiers);
        var origin = rules.SettlementArea(home);
        var map = content.Military!;
        WorldPosition? best = null;
        int bestScore = int.MinValue, deadline = 0;
        // Sample the incoming route on our side of the front. Prefer an approach to slow
        // terrain or a narrow pass. Only the winner needs an actual route from the garrison.
        for (int i = path.CellCount / 3; i < path.CellCount - 1; i += Math.Max(1, path.CellCount / 8))
        {
            var cell = path.Cells[i];
            var point = MapCoordinates.Center(cell);
            if (Geography.BuildingAt(cell) is not null || rules.Map.IsWater(point) ||
                rules.RegionAt(point) is not int region || engine.GetSettlement(region)?.OwnerId != Owner ||
                travel.Map.PassageCost(point, travel.Shape, travel.Mode, []) is null) continue;
            int arrival = enemy.DepartureDaysRemaining + path.Days * i / path.CellCount;
            int lead = arrival - travel.OptimisticDays(origin, travel.AreaAt(point));
            if (lead < 0 || origin.IntersectsExpanded(travel.AreaAt(point), MapCoordinates.UnitsPerCell)) continue;
            int score = -Math.Abs(lead - 1);
            var ahead = path.Cells[i - 1];
            if (Policy.SlowTerrainIds.Contains(map.TerrainIds[ahead.Y * map.Width + ahead.X])) score += 3;
            if (Policy.SlowTerrainIds.Contains(map.TerrainIds[cell.Y * map.Width + cell.X])) score -= 3;
            int dx = Math.Sign(cell.Y - ahead.Y), dy = Math.Sign(ahead.X - cell.X);
            if (Blocked(cell.X + dx, cell.Y + dy) || Blocked(cell.X - dx, cell.Y - dy)) score += 2;
            if (score <= bestScore) continue;
            best = point;
            bestScore = score;
            deadline = arrival;
        }
        if (best is not { } via || RouteFrom(home, command.FormationId, command.NavalFormationId,
            new(MilitaryOrderKind.Move, via, null), command.Policies, command.Soldiers) is not
            { Obstacle: false, HostileBuilding: false, Water: false } route || route.Days > deadline) return command;
        return command with { Waypoint = via, DepartureDelayDays = Math.Min(command.DepartureDelayDays, deadline - route.Days) };

        bool Blocked(int x, int y) => x < 0 || y < 0 || x >= map.Width || y >= map.Height ||
            travel.Map.PassageCost(MapCoordinates.Center(new(x, y)), travel.Shape, travel.Mode, []) is null;
    }
}
