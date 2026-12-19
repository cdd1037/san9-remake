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
    BattlefieldAssessment battlefield, GarrisonIntel garrisons, SiegeAssessment sieges, TacticSelection selection)
{
    internal AssaultNeed Assess(SettlementState target, AssaultPolicy policy, int arrival,
        bool opening = false, MarchRisk? risk = null)
    {
        int deadline = arrival + ReinforcementWindow;
        long defense = battlefield.Defense(target, deadline);
        var support = Committed(target, deadline, arrival);
        // A defender able to reinforce before contact changes the odds of the
        // opening itself. Later waves see the actual battle and known arrivals.
        if (opening && support.Total == 0 && !forces.Force.IsBarbarian && target.Soldiers > 0 &&
            forces.Fortified(target) && CanReceive(target))
            defense += PotentialRelief(target, arrival, risk);
        var contest = forces.Force.IsBarbarian ? default : sieges.Contest(target);
        long advantage = policy.Advantage(defense - contest.LossBefore(arrival, target.Soldiers));
        return new(defense, support, advantage - support.Total, policy.MinimumWave(defense) - support.Total, contest);
    }

    private AttackSupport Committed(SettlementState target, int days, int contact)
    {
        long total = 0;
        var mix = new AssaultMix();
        int? last = null;
        foreach (var unit in forces.World.Units)
        {
            if (unit.HasForcedReturn || battlefield.AssaultOrder(unit, target) is not { } order ||
                navigation.OrderDays(unit, order, days) is not int arrival || arrival > days) continue;
            int until = sieges.SupportUntil(target, unit, arrival);
            if (until < Math.Max(arrival, contact)) continue;
            last = Math.Min(last ?? int.MaxValue, until);
            if (unit.OwnerId == forces.Owner)
            {
                // Wounds indicate pressure, not an observed daily rate. Never discount marching units.
                long risk = target.Soldiers > 0 && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == target.Id
                    ? Math.Min(unit.Soldiers / 2, unit.Soldiers / 5L + unit.Wounded) : 0;
                mix = mix.Add(forces.IsSiege(unit.FormationId), unit.Soldiers, risk);
            }
            total += unit.Soldiers;
        }
        return new(mix, total, last);
    }

    internal int SupportUntil(SettlementState target, UnitState unit, int arrival) =>
        sieges.SupportUntil(target, unit, arrival);

    // A lone, unstaffed outpost can be taken by a single secondary commander.
    internal bool CanDetach(SettlementState target, Allocation column, AssaultNeed need, long relief) =>
        !forces.Force.IsBarbarian && target.CanHostPersons && !forces.Fortified(target) &&
        target.Facility?.BuilderUnitId is null && need.Contest.Total == 0 && need.Support.Total == 0 &&
        relief == 0 && column.Source.Risk is null && column.Soldiers == MinimumAttack(column.Source.Origin.Place) &&
        need.Defense * 2 < column.Soldiers && garrisons.Residents(target).Count == 0;

    // Price even the first column against the remaining mission. An exposed
    // route needs the full strength used to assess its risk.
    internal uint ColumnSize(AttackSource source, long demand, int teams = 0, long assigned = 0)
    {
        var origin = source.Origin;
        if (teams >= origin.Officers.Length - 1) return 0;
        long available = Math.Min(origin.Potential - assigned, forces.Capacity(origin.Officers[teams]));
        long minimum = MinimumAttack(origin.Place);
        if (!forces.Force.IsBarbarian)
        {
            available = Math.Min(available, forces.FormationCapacity(origin.Formations));
            if (source.Risk is null)
                available = Math.Min(available, Math.Max(1, (demand + minimum - 1) / minimum) * minimum);
        }
        return available >= minimum ? (uint)available : 0;
    }

    // Each allocation consumes a commander and an order. Re-rank the next available
    // commander at each origin until demand is covered or no team can leave.
    internal List<Allocation> Allocate(SettlementState target, List<AttackSource> sources, long demand, long required,
        AssaultTiming? timing = null)
    {
        var output = new List<Allocation>();
        var used = new Dictionary<AttackSource, (long Soldiers, int Teams)>();
        int slots = AttackSlots(forces.Force, orders.Remaining);
        int latest = 0;
        long taken = 0;
        long desired = Math.Max(required, demand);
        while (output.Count < slots && (output.Count == 0 || taken < desired))
        {
            AttackSource? best = null;
            long score = -1;
            uint amount = 0;
            foreach (var source in sources)
            {
                var origin = source.Origin;
                var (assigned, teams) = used.GetValueOrDefault(source);
                uint available = ColumnSize(source, desired - taken, teams, assigned);
                if (available == 0) continue;
                long value = source.Value(available);
                // Prefer a second direction among comparable, synchronized columns.
                // The preference affects selection only, never combat strength.
                if (timing is { } schedule && !forces.Force.IsBarbarian && output.Count > 0 && teams == 0 &&
                    target.Soldiers > 0 &&
                    schedule.Miss(Math.Min(output[0].Source.Days, source.Days), Math.Max(latest, source.Days)) == 0 &&
                    OppositeSides(forces.Rules.Place(output[0].Source.Origin.Place).Position, forces.Rules.Place(origin.Place).Position,
                        forces.Rules.Place(target).Position))
                    value += Math.Min(value / 4, target.Soldiers / 10);
                if (value <= score) continue;
                best = source;
                score = value;
                amount = available;
            }
            if (best is null) break;
            output.Add(new(best, amount));
            latest = Math.Max(latest, best.Days);
            var prior = used.GetValueOrDefault(best);
            used[best] = (prior.Soldiers + amount, prior.Teams + 1);
            taken += amount;
        }
        return output;
    }

    internal static long GarrisonDemand(SettlementState target) =>
        (long)target.Soldiers * (1000 - Math.Max(0, 200 - target.Durability)) / 1000;

    internal bool MayAdvance(SettlementState target, AttackOrigin[] origins, bool directed, AiGroup group)
    {
        var policy = PolicyFor(target, group);
        long first = policy.MinimumWave(target.Soldiers), depth = policy.Advantage(target.Soldiers);
        bool canBuild = !forces.Force.IsBarbarian && target.Soldiers > 0 &&
            forces.Rules.ConstructionFormations is not null && forces.Content.UnbuiltPlaces.Length > 0;
        foreach (var origin in origins)
        {
            if (!forces.CanStage(origin.Place, target, directed)) continue;
            first -= origin.Potential;
            depth -= origin.Available;
            // A forward post can replace a weak opening, never the campaign's depth.
            if (canBuild && origin.Place.Kind == SettlementKind.City) first = 0;
            if (first <= 0 && depth <= 0) return true;
        }
        // Only real partners can change the minimum wave. A rival may reduce
        // the advantage required, so time its assault only if that could matter.
        return first <= 0 && battlefield.Pressure(target.Id).Length > 0 ||
            forces.World.Units.Any(u => battlefield.AssaultOrder(u, target) is not null);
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

    internal long OpeningDemand(SettlementState target, AttackSource first,
        AssaultPolicy policy, AssaultNeed need)
    {
        long relief = need.Defense - target.Soldiers;
        if (target.Soldiers == 0)
            return HoldingThreat(target, relief * 2).Troops - need.Support.Own;
        long garrison = GarrisonDemand(target);
        int percent = policy.DemandPercent;
        if (need.Support.Total == 0 && policy.Leader is { } leader) percent += AssessAssault(leader, target, first);
        return (garrison + relief) * percent / 100 - need.Support.Own;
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
        long best = 0;
        long Relief(long amount, int days) => days <= window ? amount * 2 / 3 : amount / 2;
        foreach (var source in forces.World.Settlements)
        {
            if (source.Id == target.Id || source.OwnerId != owner || source.Soldiers <= 1000 ||
                !CanReceive(source) || source.ConfusionDaysRemaining > 0 || !forces.Rules.TryPlace(source, out _)) continue;
            // A forecast sortie on the approach cannot also reinforce the destination.
            if (approachRisk?.Sites.TryGetValue(source.Id, out var exposure) == true && exposure.Sortie > 0) continue;
            long reserve = battlefield.StandingGuard(source);
            if (source.Soldiers <= reserve) continue;
            int days = travel.OptimisticDays(forces.Rules.SettlementArea(source), destination);
            if (days > deadline || Relief(Math.Min(space, source.Soldiers - reserve), days) <= best)
                continue;
            // Project no future invasions. Use current commitments against the donor.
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
            if (Relief(amount, days) <= best ||
                navigation.OpenRoadDays(owner, source, target, travel, deadline) is not int actual) continue;
            best = Math.Max(best, Relief(amount, actual));
        }
        return best;
    }

    private (long Troops, int Days) HoldingThreat(SettlementState site, long threat)
    {
        if (!site.CanHostPersons) return (threat, 0);
        var geography = forces.Geography;
        bool decisive = site.Kind == SettlementKind.City && site.OwnerId is int enemy && geography.CityCount(enemy) == 1;
        int deadline = 0;
        foreach (var other in forces.Nearby(site))
        {
            if (other.Id == site.Id || decisive && other.OwnerId == site.OwnerId) continue;
            var response = battlefield.Counterattack(other, site, threat);
            if (response.Troops > threat) (threat, deadline) = response;
        }
        return (threat, deadline);
    }

    // Compare the first local counterattack with the troops likely to remain on site.
    // This is a ranking cost, never a veto. Do not spend a second time the officers
    // or soldiers already committed to the opening wave or to a different defense.
    internal long HoldingShortfall(Assault attack, Reserves reserves, long delivered)
    {
        var site = attack.Target;
        if (!site.CanHostPersons || attack.Sources.Count == 0 ||
            !forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int march) ||
            !forces.Rules.ValidFormationPair(march, forces.Rules.BasicNavalFormationId)) return 0;
        var travel = forces.Rules.Travel(march, forces.Rules.BasicNavalFormationId, 10000);
        if (travel.DailyBudget <= 0) return 0;
        var destination = forces.Rules.SettlementArea(site);
        long holding = Math.Max(0, attack.Need.Support.Own + delivered - attack.Need.Defense / 2);
        var (threat, deadline) = HoldingThreat(site, holding);
        if (threat == holding) return 0;
        long gap = threat - holding;
        long best = 0;
        foreach (var origin in reserves.Origins.Values)
        {
            int id = origin.Place.Id;
            if (reserves.Musters.Used.Contains(id) || attack.Columns.Any(c => c.Source.Origin.Place.Id == id) ||
                travel.OptimisticDays(forces.Rules.SettlementArea(origin.Place), destination) > deadline) continue;
            var post = reserves.Situation.Posts[id];
            long available = Math.Min(origin.Potential, Math.Min(forces.Capacity(origin.Officers[0]), origin.Place.Soldiers - post.Hold()));
            if (post.Defends is not null || available <= best ||
                navigation.OpenRoadDays(forces.Owner, origin.Place, site, travel, deadline) is null) continue;
            best = available;
            if (best >= gap) return 0;
        }
        return gap - best;
    }
}
