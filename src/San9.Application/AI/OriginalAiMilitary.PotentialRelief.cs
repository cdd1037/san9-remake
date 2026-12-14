using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Estimate one nearby response, not the defender's future turn. No access to its
    // tasks or next orders. Apply the same command count bound as an attacking wave.
    private long PotentialRelief(SettlementState target, int approach)
    {
        const uint team = 10000;
        int window = Math.Min(ResponseDays, approach - ReinforcementWindow);
        if (window <= 0 || target.OwnerId is not int owner ||
            target.ConfusionDaysRemaining > 0 || !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march) ||
            !rules.Formations.TryGetValue(march, out var land)) return 0;
        long space = FreeCapacity(target);
        if (space <= 0) return 0;
        var force = World.Forces.First(f => f.Id == owner);
        int? naval = rules.BasicNavalFormationId;
        if (!rules.CanSelectFormation(force, march) || !rules.ValidFormationPair(march, naval)) return 0;
        uint capacity = Math.Min(team, land.SoldierCapacity);
        if (naval is int ship) capacity = Math.Min(capacity, rules.Formations[ship].SoldierCapacity);
        if (capacity == 0 || land.MovementBudget <= 0) return 0;
        var travel = rules.Travel(march, naval, capacity);
        var destination = rules.SettlementArea(target);
        int deadline = Math.Min(ResponseDays, window + ReinforcementWindow / 2);
        long best = 0, available = 0;
        WorldPosition start = default;
        foreach (var source in Related(target.Id))
        {
            if (source.Id == target.Id || source.OwnerId != owner || source.Soldiers <= 1000 ||
                !CanReceive(source) || source.ConfusionDaysRemaining > 0 || !rules.TryPlace(source, out var place)) continue;
            long reserve = Fortified(source) ? team : 0;
            if (source.Soldiers <= reserve) continue;
            int days = travel.OptimisticDays(rules.SettlementArea(source), destination);
            if (days > deadline || Math.Min(space, source.Soldiers - reserve) * ResponseDays / (ResponseDays + days) <= best)
                continue;
            // Pressure() indexes our own holdings. For a foreign source use only
            // current attacks, without projecting detours or querying their routes.
            long pressure = 0;
            foreach (var unit in World.Units)
                if (unit.OwnerId != owner && Active(unit) && unit.EffectiveOrder is
                    { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == source.Id)
                    pressure += unit.Soldiers;
            long usable = Math.Min(space, source.Soldiers - Math.Max(reserve, pressure));
            if (usable <= 0) continue;
            long command = 0;
            int teams = 0;
            foreach (var officer in World.Officers)
            {
                if (officer.OwnerId != owner || officer.SettlementId != source.Id || officer.UnitId is not null ||
                    officer.IsDormant || !officer.IsServing) continue;
                command += Math.Min(capacity, CommanderCapacity.Read(force, officer, Governance));
                teams++;
                if (command >= usable || teams >= MaximumWaveSize) break;
            }
            long amount = Math.Min(usable, command);
            long score = amount * ResponseDays / (ResponseDays + days);
            if (score <= best) continue;
            best = score;
            available = amount;
            start = place.Position;
        }
        if (available == 0) return 0;

        paths++;
        var path = planning.TerrainRoutes.FindRouteIntoRange(travel.Map, start, destination, travel.Shape, travel.Mode);
        if (!path.Reachable || path.Cost > (long)deadline * travel.DailyBudget) return 0;
        var geography = Geography;
        foreach (var step in path.Steps)
            if (geography.BuildingAt(MapCoordinates.Cell(step)) is int id && id != target.Id &&
                engine.GetSettlement(id) is { } building && (Obstacle(building) ||
                    building.OwnerId is int other && owner != other && OriginalAiStrategy.IsOpponent(World, owner, other))) return 0;
        return path.Cost <= (long)window * travel.DailyBudget ? available * 2 / 3 : available / 2;
    }
}
