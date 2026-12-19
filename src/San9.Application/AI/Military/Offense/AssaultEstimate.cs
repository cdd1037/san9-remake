using System.Collections.Immutable;
using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultEstimate(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, GarrisonIntel garrisons, TacticSelection selection)
{
    private uint ColumnCapacity(AttackOrigin origin, int index)
    {
        uint command = forces.Capacity(origin.Officers[index]);
        return forces.Force.IsBarbarian ? command : Math.Min(command, forces.FormationCapacity(origin.Formations));
    }

    // Each allocation consumes a commander and an order. Re-rank the next available
    // commander at each origin until demand is covered or no team can leave.
    internal List<Allocation> Allocate(SettlementState target, List<AttackSource> sources, long demand, long required)
    {
        var output = new List<Allocation>();
        var used = new Dictionary<AttackSource, (long Soldiers, int Teams)>();
        int slots = AttackSlots(forces.Force, orders.Remaining);
        long taken = 0;
        while (output.Count < slots && (output.Count == 0 || taken <= demand || taken < required))
        {
            AttackSource? best = null;
            long score = -1;
            uint amount = 0;
            foreach (var source in sources)
            {
                var origin = source.Origin;
                var (assigned, teams) = used.GetValueOrDefault(source);
                if (teams >= origin.Officers.Length - 1) continue;
                long available = Math.Min(origin.Potential - assigned, ColumnCapacity(origin, teams));
                if (available < MinimumAttack(origin.Place)) continue;
                long value = source.Value(available);
                // Prefer a second direction among comparable, synchronized columns.
                // The preference affects selection only, never combat strength.
                if (!forces.Force.IsBarbarian && output.Count > 0 && teams == 0 && target.Soldiers > 0 &&
                    Math.Abs(output[0].Source.Days - source.Days) <= ReinforcementWindow &&
                    OppositeSides(forces.Rules.Place(output[0].Source.Origin.Place).Position, forces.Rules.Place(origin.Place).Position,
                        forces.Rules.Place(target).Position))
                    value += Math.Min(value / 4, target.Soldiers / 10);
                if (value <= score) continue;
                best = source;
                score = value;
                amount = (uint)available;
            }
            if (best is null) break;
            output.Add(new(best, amount));
            var prior = used.GetValueOrDefault(best);
            used[best] = (prior.Soldiers + amount, prior.Teams + 1);
            taken += amount;
        }
        return output;
    }

    internal long Demand(SettlementState target)
    {
        if (target.OwnerId is not null)
            return (long)target.Soldiers * (1000 - Math.Max(0, 200 - target.Durability)) / 1000;
        long soldiers = 0, count = 0;
        foreach (var place in forces.Nearby(target))
            if (place.OwnerId != forces.Owner) { soldiers += place.Soldiers; count++; }
        return soldiers / Math.Max(1, count) * 40 / 100;
    }

    internal bool MayAdvance(SettlementState target, AttackOrigin[] origins, bool directed)
    {
        long needed = PolicyFor(target).MinimumWave(target.Soldiers);
        foreach (var origin in origins)
        {
            if (!forces.CanStage(origin.Place, target, directed)) continue;
            needed -= origin.Potential;
            if (needed <= 0) return true;
            if (origin.Place.Kind == SettlementKind.City && target.Soldiers > origin.Place.Soldiers / 2 &&
                forces.Rules.ConstructionFormations is not null && forces.Content.UnbuiltPlaces.Length > 0) return true;
        }
        return forces.World.Units.Any(u => Active(u) && u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order &&
            order.SettlementId == target.Id && battlefield.PartnersAgainst(target, u.OwnerId));
    }

    internal AssaultPolicy PolicyFor(SettlementState target, AiGroup group = AiGroup.Unassigned)
    {
        if (target.Kind != SettlementKind.City && battlefield.Coalition(target) &&
            forces.World.Simulation.AttackRequests.Any(r => r.RequestedForceId == forces.Owner && r.RemainingXun > 0 &&
                r.TargetSettlementId == target.Id && r.TargetForceId == target.OwnerId))
            return new(75, 50, 200);
        int margin = group == AiGroup.Favored ? 25 : 0;
        if (forces.Force.IsBarbarian) return new(forces.Aggressive ? 100 : 125 + margin, 40, 200);
        var leader = forces.DecisionMaker;
        if (forces.Aggressive) return new(100, 40, 170, leader);
        return leader?.Personality switch
        {
            0 => new(105 + margin, 60, 170, leader),
            2 => new(125 + margin, 80, 190, leader),
            3 => new(140 + margin, 90, 220, leader),
            _ => new(115 + margin, 70, 200, leader)
        };
    }

    internal (long Demand, long Relief) OpeningDemand(SettlementState target, List<AttackSource> sources,
        AssaultPolicy policy, long garrison, long defense)
    {
        // The first team deploys at full capacity. Only a second team can change the allocation.
        var first = sources.MinBy(s => s.Days)!;
        var origin = first.Origin;
        bool canAdd = orders.Remaining > 1 && (sources.Count > 1 || origin.Officers.Length >= 3 &&
            origin.Potential >= (long)ColumnCapacity(origin, 0) + MinimumAttack(origin.Place));
        int percent = policy.DemandPercent;
        if (canAdd && policy.Leader is { } leader) percent += AssessAssault(leader, target, first);

        // Unissued relief can justify a larger opening wave, never veto a viable attack.
        long relief = 0;
        if (!forces.Force.IsBarbarian && forces.Fortified(target) && CanReceive(target))
        {
            relief = defense - target.Soldiers;
            if (canAdd && sources.Sum(s => s.Origin.Potential) > (garrison + relief) * percent / 100)
                relief += PotentialRelief(target, first.Days, first.Risk);
        }
        return ((garrison + relief) * percent / 100, relief);
    }

    private int AssessAssault(OfficerState leader, SettlementState target, AttackSource main)
    {
        // Use the earliest projected column and the strongest resident defender.
        // Only an already viable opening wave needs this estimate.
        int attack = forces.Ability(main.Origin.Officers[0]).Leadership;
        int defense = garrisons.ResidentLeadership(target);

        int adjustment = Math.Clamp((defense - attack) / 3, -10, 10);
        adjustment += Math.Min(10, main.Days / ReinforcementWindow * 2);
        if (!forces.Fortified(target)) adjustment -= 5;
        else if (target.Durability >= 200)
            adjustment += HasSiegeOption(main.Origin, target) ? -5 : 5;

        // A less experienced decision maker stays closer to the temperament baseline.
        var ability = forces.Ability(leader);
        int judgment = (int)Math.Min(100, ((long)ability.Leadership + ability.Intelligence) / 2);
        return Math.Clamp(adjustment, -15, 15) * judgment / 100;
    }

    private bool HasSiegeOption(AttackOrigin origin, SettlementState target)
    {
        var area = forces.Rules.SettlementArea(target);
        foreach (var f in forces.Rules.Formations.Values)
            if (forces.IsSiege(f.Id) && f.Combat is not null && f.DeploymentCost <= forces.Corps.Treasury.Money &&
                f.SoldierCapacity >= MinimumAttack(origin.Place) && forces.Rules.CanSelectFormation(forces.Force, f.Id) &&
                forces.Rules.CanAttackTarget(f.Attack, area, true) &&
                (f.RequiredTacticId is not int tactic || selection.HasTactic(origin.Officers, tactic))) return true;
        return false;
    }

    // Estimate one nearby response, not the defender's future turn. No access to its
    // tasks or next orders. Limit relief by the receiving space and the available troops.
    private long PotentialRelief(SettlementState target, int approach, MarchRisk? approachRisk)
    {
        const uint team = 10000;
        int window = Math.Min(ResponseDays, approach - ReinforcementWindow);
        if (window <= 0 || target.OwnerId is not int owner ||
            target.ConfusionDaysRemaining > 0 || !forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int march) ||
            !forces.Rules.Formations.TryGetValue(march, out var land)) return 0;
        long space = battlefield.FreeCapacity(target);
        if (space <= 0) return 0;
        var force = forces.World.Forces.First(f => f.Id == owner);
        int? naval = forces.Rules.BasicNavalFormationId;
        if (!forces.Rules.CanSelectFormation(force, march) || !forces.Rules.ValidFormationPair(march, naval)) return 0;
        uint capacity = Math.Min(team, land.SoldierCapacity);
        if (naval is int ship) capacity = Math.Min(capacity, forces.Rules.Formations[ship].SoldierCapacity);
        if (capacity == 0 || land.MovementBudget <= 0) return 0;
        var travel = forces.Rules.Travel(march, naval, capacity);
        var destination = forces.Rules.SettlementArea(target);
        int deadline = Math.Min(ResponseDays, window + ReinforcementWindow / 2);
        long best = 0, available = 0;
        SettlementState? reinforcement = null;
        foreach (var source in forces.World.Settlements)
        {
            if (source.Id == target.Id || source.OwnerId != owner || source.Soldiers <= 1000 ||
                !CanReceive(source) || source.ConfusionDaysRemaining > 0 || !forces.Rules.TryPlace(source, out _)) continue;
            // A forecast sortie on the approach cannot also reinforce the destination.
            if (approachRisk?.Sites.TryGetValue(source.Id, out var exposure) == true && exposure.Sortie > 0) continue;
            long reserve = forces.Fortified(source) ? team : 0;
            if (source.Soldiers <= reserve) continue;
            int days = travel.OptimisticDays(forces.Rules.SettlementArea(source), destination);
            if (days > deadline || TimelyStrength(Math.Min(space, source.Soldiers - reserve), days) <= best)
                continue;
            // Pressure() indexes our own holdings. For a foreign source use only
            // current attacks, without projecting detours or querying their routes.
            long pressure = 0;
            foreach (var unit in forces.World.Units)
                if (unit.OwnerId != owner && Active(unit) && unit.EffectiveOrder is
                    { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == source.Id)
                    pressure += unit.Soldiers;
            long usable = Math.Min(space, source.Soldiers - Math.Max(reserve, pressure));
            if (usable <= 0) continue;
            long command = 0;
            foreach (var officer in garrisons.Residents(source))
            {
                command += Math.Min(capacity, CommanderCapacity.Read(force, officer, forces.Governance));
                if (command >= usable) break;
            }
            long amount = Math.Min(usable, command);
            long score = TimelyStrength(amount, days);
            if (score <= best) continue;
            best = score;
            available = amount;
            reinforcement = source;
        }
        if (reinforcement is null) return 0;

        int? daysToTarget = navigation.OpenRoadDays(owner, reinforcement, target, travel, deadline);
        if (daysToTarget is null) return 0;
        return daysToTarget <= window ? available * 2 / 3 : available / 2;
    }

    // Compare the first local counterattack with the troops likely to remain on site.
    // This is a ranking cost, never a veto. Do not spend a second time the officers
    // or soldiers already committed to the opening wave or to a different defense.
    internal long HoldingShortfall(Assault attack, Reserves reserves)
    {
        var site = attack.Target;
        if (!site.CanHostPersons || attack.Sources.Count == 0 ||
            !forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int march) ||
            !forces.Rules.ValidFormationPair(march, forces.Rules.BasicNavalFormationId)) return 0;
        var travel = forces.Rules.Travel(march, forces.Rules.BasicNavalFormationId, 10000);
        if (travel.DailyBudget <= 0) return 0;
        var destination = forces.Rules.SettlementArea(site);
        var geography = forces.Geography;
        bool decisive = site.Kind == SettlementKind.City && site.OwnerId is int enemy && geography.CityCount(enemy) == 1;
        long threat = 0;
        SettlementState? rival = null;
        foreach (var other in forces.World.Settlements)
        {
            if (other.Id == site.Id || other.IsDestroyed || other.IsDormant ||
                other.OwnerId is not int owner || owner == forces.Owner || decisive && owner == site.OwnerId) continue;
            long amount = battlefield.MobileThreat(other, battlefield.Holdings, 30 + 10 * forces.Caution, threat);
            if (amount <= threat || !forces.Rules.TryPlace(other, out _) ||
                travel.OptimisticDays(forces.Rules.SettlementArea(other), destination) > ResponseDays) continue;
            threat = amount;
            rival = other;
        }
        if (rival is null || threat <= attack.Support.Own - attack.Defense / 2) return 0;

        long demand = Demand(site) * (site.Soldiers == 0 ? 200 : attack.Policy.DemandPercent) / 100;
        var wave = Allocate(site, attack.Sources, demand - attack.Support.Own, attack.Required);
        long holding = attack.Support.Own;
        foreach (var column in wave)
            holding += Math.Max(0, column.Soldiers - (column.Source.Risk?.Loss ?? 0));
        holding = Math.Max(0, holding - attack.Defense / 2);
        if (holding >= threat || navigation.OpenRoadDays(rival.OwnerId!.Value, rival, site, travel,
            ResponseDays) is not int deadline) return 0;

        long gap = threat - holding;
        AttackOrigin? support = null;
        long best = 0;
        foreach (var origin in reserves.Origins.Values)
        {
            int id = origin.Place.Id;
            if (reserves.Musters.Used.Contains(id) || wave.Any(c => c.Source.Origin.Place.Id == id) ||
                travel.OptimisticDays(forces.Rules.SettlementArea(origin.Place), destination) > deadline) continue;
            var post = reserves.Situation.Posts[id];
            long available = Math.Min(origin.Potential, Math.Min(forces.Capacity(origin.Officers[0]), origin.Place.Soldiers - post.Hold()));
            if (post.Defends is not null || available <= best) continue;
            best = available;
            support = origin;
        }
        if (support is not null && navigation.OpenRoadDays(forces.Owner, support.Place, site, travel, deadline) is not null)
            gap -= best;
        return Math.Max(0, gap);
    }
}
