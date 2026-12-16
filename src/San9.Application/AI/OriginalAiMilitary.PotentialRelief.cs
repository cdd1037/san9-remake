using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Estimate one nearby response, not the defender's future turn. No access to its
    // tasks or next orders. Apply the same command count bound as an attacking wave.
    private long PotentialRelief(SettlementState target, int approach, MarchRisk? approachRisk)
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
        SettlementState? reinforcement = null;
        foreach (var source in Related(target.Id))
        {
            if (source.Id == target.Id || source.OwnerId != owner || source.Soldiers <= 1000 ||
                !CanReceive(source) || source.ConfusionDaysRemaining > 0 || !rules.TryPlace(source, out _)) continue;
            // A forecast sortie on the approach cannot also reinforce the destination.
            if (approachRisk?.Sites.TryGetValue(source.Id, out var exposure) == true && exposure.Sortie > 0) continue;
            long reserve = Fortified(source) ? team : 0;
            if (source.Soldiers <= reserve) continue;
            int days = travel.OptimisticDays(rules.SettlementArea(source), destination);
            if (days > deadline || TimelyStrength(Math.Min(space, source.Soldiers - reserve), days) <= best)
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
            foreach (var officer in Observe(source).Officers)
            {
                command += Math.Min(capacity, CommanderCapacity.Read(force, officer, Governance));
                teams++;
                if (command >= usable || teams >= MaximumWaveSize) break;
            }
            long amount = Math.Min(usable, command);
            long score = TimelyStrength(amount, days);
            if (score <= best) continue;
            best = score;
            available = amount;
            reinforcement = source;
        }
        if (reinforcement is null) return 0;

        int? daysToTarget = OpenRoadDays(owner, reinforcement, target, travel, deadline);
        if (daysToTarget is null) return 0;
        return daysToTarget <= window ? available * 2 / 3 : available / 2;
    }

    // Compare the first local counterattack with the troops likely to remain on site.
    // This is a ranking cost, never a veto. Do not spend a second time the officers
    // or soldiers already committed to the opening wave or to a different defense.
    private long HoldingShortfall(Assault attack, Reserves reserves)
    {
        var site = attack.Target;
        if (!site.CanHostPersons || attack.Sources.Count == 0 ||
            !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march) ||
            !rules.ValidFormationPair(march, rules.BasicNavalFormationId)) return 0;
        var travel = rules.Travel(march, rules.BasicNavalFormationId, 10000);
        if (travel.DailyBudget <= 0) return 0;
        var destination = rules.SettlementArea(site);
        var geography = Geography;
        bool decisive = site.Kind == SettlementKind.City && site.OwnerId is int enemy && geography.CityCount(enemy) == 1;
        long threat = 0;
        SettlementState? rival = null;
        void Consider(int id)
        {
            if (id == site.Id || engine.GetSettlement(id) is not { OwnerId: int owner } other ||
                decisive && owner == site.OwnerId || !rules.TryPlace(other, out _)) return;
            long amount = MobileThreat(other, Holdings, 30 + 10 * Caution, threat);
            if (amount <= threat || travel.OptimisticDays(rules.SettlementArea(other), destination) > ResponseDays) return;
            threat = amount;
            rival = other;
        }
        foreach (var neighbor in geography.Neighbors(site.Id)) Consider(neighbor.Id);
        if (site.Kind == SettlementKind.City)
            foreach (int city in CityNeighbors.Neighbors(site.Id)) Consider(city);
        if (rival is null || threat <= attack.Support.Own - attack.Defense / 2) return 0;

        long demand = Demand(site) * (site.Soldiers == 0 ? 200 : attack.Policy.DemandPercent) / 100;
        var wave = Allocate(site, attack.Sources, demand - attack.Support.Own, attack.Required);
        long holding = attack.Support.Own;
        foreach (var column in wave)
            holding += Math.Max(0, column.Soldiers - (column.Source.Risk?.Loss ?? 0));
        holding = Math.Max(0, holding - attack.Defense / 2);
        if (holding >= threat || OpenRoadDays(rival.OwnerId!.Value, rival, site, travel,
            ResponseDays) is not int deadline) return 0;

        long gap = threat - holding;
        AttackOrigin? support = null;
        long best = 0;
        foreach (var origin in reserves.Origins.Values)
        {
            int id = origin.Place.Id;
            if (reserves.Musters.Used.Contains(id) || wave.Any(c => c.Source.Origin.Place.Id == id) ||
                !Local(id, site.Id) || travel.OptimisticDays(rules.SettlementArea(origin.Place), destination) > deadline) continue;
            var post = reserves.Situation.Posts[id];
            long available = Math.Min(origin.Potential, Math.Min(Capacity(origin.Officers[0]), origin.Place.Soldiers - post.Hold()));
            if (post.Defends is not null || available <= best) continue;
            best = available;
            support = origin;
        }
        if (support is not null && OpenRoadDays(Owner, support.Place, site, travel, deadline) is not null)
            gap -= best;
        return Math.Max(0, gap);
    }

    private int? OpenRoadDays(int owner, SettlementState start, SettlementState target, UnitTravel travel, int deadline)
    {
        var path = Connection(start, target, travel);
        if (path.Status != RouteReachability.Reachable || path.Cost > (long)deadline * travel.DailyBudget) return null;
        var geography = Geography;
        foreach (var cell in path.Cells)
            if (geography.BuildingAt(cell) is int id && id != target.Id &&
                engine.GetSettlement(id) is { } building && (Obstacle(building) ||
                    building.OwnerId is int other && owner != other && OriginalAiStrategy.IsOpponent(World, owner, other))) return null;
        return (int)((path.Cost + travel.DailyBudget - 1) / travel.DailyBudget);
    }
}
