using San9.Application.AI.Domestic;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class MusterPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, GarrisonIntel garrisons, AssaultEstimate estimates,
    FormationPlanner formations, MarchApproach approaches, TransportPlanner transport)
{
    // A weaker post on the road is a separate first objective. Only a
    // stronger post belonging to the same enemy justifies evaluating a bypass.
    internal static bool MayBypass(SettlementState step, SettlementState objective) =>
        step.OwnerId == objective.OwnerId && step.Soldiers > objective.Soldiers;

    internal Assemblies PlanAssemblies(Situation situation, AiGroup group, CampaignTurn turn,
        IReadOnlyDictionary<int, AttackOrigin> origins)
    {
        if (situation.Goals.Count == 0)
            return new(0, 0, forces.World.Clock.DayNumber, turn.Occupied);
        var result = new Assemblies(forces.OffensiveFunds, orders.Limit, forces.World.Clock.DayNumber, turn.Occupied);
        bool Available(Post post) => post.Threat == 0 && !result.Used.Contains(post.Place.Id) &&
            post.Place.ConfusionDaysRemaining == 0 && !battlefield.IsAttackDestination(post.Place.Id) &&
            forces.CanStartSettlementWork(post.Place.Id);
        result.Donors = situation.Posts.Values.Where(b => Available(b) && b.Staff > 0).ToArray();
        foreach (var goal in situation.Goals)
        {
            if (result.Slots == 0) break;
            var target = goal.Place;
            if (turn.Handled.Contains(target.Id) || goal.Committed > 0 ||
                !goal.Worthwhile(goal.AfterDays(ReinforcementWindow)) ||
                turn.Continuing.Any(c => c.ObjectiveId == target.Id || c.TargetId == target.Id)) continue;
            // Check local candidates before timing the defender's returning units.
            var bases = goal.Bases.Where(b => b.Staff > 0 && Available(b)).ToArray();
            if (bases.Length == 0 || bases.All(b => b.Staff < 2) &&
                !result.Donors.Any(p => p.Present >= 2 && !result.Used.Contains(p.Place.Id))) continue;
            var policy = estimates.PolicyFor(target, group);
            var ready = new List<AttackOrigin>();
            foreach (var post in bases)
            {
                if (origins.TryGetValue(post.Place.Id, out var origin) &&
                    origin.Against(post, target.Id) is { } source) ready.Add(source);
            }
            // Partners and rival attrition can only lower the required strength.
            // Skip their route forecasts if this front already covers the defenders.
            long strength = ready.Sum(o => o.Potential);
            if (strength >= policy.Advantage(target.Soldiers) &&
                strength >= policy.Advantage(battlefield.Defense(target))) continue;
            var balance = estimates.Assess(target, policy, ReinforcementWindow);
            if (strength >= balance.Total || balance.TooLate(ReinforcementWindow + 1, goal.Directed)) continue;
            var need = new MusterNeed(goal, policy, balance);

            foreach (var post in bases.OrderByDescending(b => b.Place.Id == goal.Previous?.BaseId)
                .ThenByDescending(b => b.Place.Soldiers + b.Incoming - b.Hold(target.Id))
                .ThenBy(b => b.Place.Id))
            {
                if (TryAssemble(need, post, ready, result)) break;
            }
        }
        return result;
    }

    private sealed record MusterNeed(Objective Goal, AssaultPolicy Policy, AssaultNeed Balance)
    {
        internal long Total => Balance.Total;
        internal long First => Balance.Minimum;
    }

    private long MusterCredit(AttackSource march, MusterNeed need, long soldiers)
    {
        long credit = approaches.MarchCredit(march.Origin.Place, need.Goal.Place, soldiers, march.Days, need.Goal.Directed);
        if (march.Risk is not { } risk) return credit;
        var exposure = new WaveExposure();
        exposure.Add(risk, 0, credit);
        return exposure.EffectiveCredit(credit, need.Policy);
    }

    // Reserve one slot for the base being prepared. A supporting post contributes
    // only troops with a reachable approach in the same arrival window.
    private AssaultOpening Partners(MusterNeed need, SettlementState home, List<AttackOrigin> ready, Assemblies pool)
    {
        var opening = new AssaultOpening(pool.Slots, pool.Money);
        if (opening.Slots < 2 || ready.Count == 0) return opening;
        foreach (var other in ready.OrderByDescending(o => o.Potential))
        {
            long missing = need.Total - opening.Strength - MinimumAttack(home);
            if (opening.Slots <= 1 || missing <= 0) break;
            if (other.Place.Id == home.Id) continue;
            var support = formations.CommandStrength(other.Place, other.Officers, other.Formations, opening.Slots - 1, opening.Money,
                Math.Min(other.Potential, missing));
            long strength = Math.Min(other.Potential, support.First);
            if (strength < MinimumAttack(other.Place) || MusterApproach(other, need, strength, 1) is not { } march ||
                !opening.Fits(march.Days)) continue;
            opening.Add(other.Place, support, strength, march.Days, march.Credit);
        }
        return opening;
    }

    private sealed record MusterForce(AttackOrigin Lead, int Staff, long Cost, int TransferDays, int Orders);

    private MusterForce? Organize(Post post, MusterNeed need, AssaultOpening opening, long troops, Assemblies pool)
    {
        var home = post.Place;
        int? keep = post.ThreatId == need.Goal.Place.Id ? null : post.CommanderId;
        // Acted officers can be ready next turn. A journey reserves a vacancy,
        // but progress is observed only after the officer arrives.
        var staff = forces.Commanders(garrisons.Residents(home).Where(p => p.Id != keep));
        if (staff.Length == 0 || formations.Basic([staff[0]], money: opening.Money) is not { } pair) return null;
        // Existing reserves count toward overall strength. Do not raise a new
        // shipment for reserves that cannot be put to use in time.
        bool reinforced = home.Soldiers + post.Incoming + post.Recovery < post.Hold(need.Goal.Place.Id) + troops;
        StrengthEstimate Estimate() => formations.CommandStrength(home, staff, pair, opening.Slots, opening.Money,
            troops, followUp: reinforced);
        bool Enough(StrengthEstimate strength) => strength.First + opening.Strength >= need.First &&
            (reinforced ? strength.Depth : strength.Commandable) >= troops;

        var force = Estimate();
        int transferDays = 0, requiredStaff = 0;
        if (!Enough(force))
        {
            if (TransferFor(home, opening.Helpers, pool) is not { } transfer ||
                forces.GetSettlement(transfer.SettlementId!.Value) is not { } donor) return null;
            staff = forces.Commanders(staff.Append(transfer));
            if (formations.Basic([staff[0]], money: opening.Money) is not { } afterTransfer) return null;
            pair = afterTransfer;
            force = Estimate();
            if (!Enough(force)) return null;
            requiredStaff = staff.Length;
            transferDays = forces.Geography.JourneyDays(donor, home);
            opening.Helpers.Add(donor.Id);
        }
        int target = Math.Max(force.Teams + 1, requiredStaff) + (keep.HasValue ? 1 : 0);
        var origin = new AttackOrigin(home, staff, troops, pair, Math.Min(troops, force.First));
        int helpers = pool.Slots - opening.Slots;
        return new(origin, target, force.Cost, transferDays, helpers + Math.Min(force.Teams, opening.Slots));
    }

    private bool TryAssemble(MusterNeed need, Post post, List<AttackOrigin> ready, Assemblies pool)
    {
        var home = post.Place;
        var goal = need.Goal;
        var opening = Partners(need, home, ready, pool);
        long troops = Math.Max(MinimumAttack(home), need.Total - opening.Strength);
        long required = post.Hold(goal.Place.Id) + troops;
        long shortage = required - home.Soldiers - post.Incoming - post.Recovery;
        if (shortage > post.Room ||
            Organize(post, need, opening, troops, pool) is not { } force) return false;
        if (home.Soldiers >= required && home.Morale >= AttackMorale && post.Present >= force.Staff) return false;
        long waiting = Math.Min(post.Incoming, required - home.Soldiers - post.Recovery);
        if (DeliveryDays(home.Id, waiting) is not int delivery ||
            Replenish(post, shortage, opening.Helpers, pool, opening.Money - force.Cost) is not { } supply) return false;
        int preparationDays = Math.Max(Math.Max(ReinforcementWindow, delivery), Math.Max(force.TransferDays, supply.Days));
        if (need.Balance.TooLate(preparationDays, goal.Directed) ||
            !goal.Worthwhile(goal.AfterDays(preparationDays, troops + opening.Soldiers)) ||
            MusterApproach(force.Lead, need, force.Lead.Potential, need.First - opening.Strength) is not { } march) return false;
        if (!opening.Fits(march.Days))
            return TryAssemble(need, post, [], pool);
        int arrival = preparationDays + Math.Max(march.Days, opening.Latest);
        if (need.Balance.TooLate(arrival, goal.Directed)) return false;

        var prior = goal.Previous is { Preparing: true } old && old.BaseId == home.Id ? old : null;
        var preparation = CampaignPreparation.Require(home, post.Present, (uint)required, force.Staff, supply.Recruit, prior?.Preparation);
        // Only ReviewCampaigns measures changes against the previous requirement.
        var phase = post.Incoming > 0 && home.Soldiers < required ? CampaignPhase.Gathering : CampaignPhase.Preparing;
        var plan = new Campaign(forces.Owner, forces.CorpsId, goal.Place.Id, goal.Place.OwnerId, goal.Place.Id,
            home.Id, phase, preparation, prior?.ProgressDay ?? forces.World.Clock.DayNumber);
        // New recruits draw rations through both phases. Convoys and the
        // resulting assault are sequential, so reserve only their peak increment.
        long recruits = FoodSupplyForecast.ReinforcementExpenditure(home.Soldiers, supply.Recruit, 1,
            home.Wounded, home.ConsumesFood);
        long daily = FoodSupplyForecast.DeploymentExpenditure((uint)Math.Max(required, home.Soldiers),
            (uint)force.Lead.Potential, 1, home.Wounded, home.ConsumesFood);
        int duration = arrival + ReinforcementWindow;
        long expense = pool.Money - opening.Money + force.Cost + supply.Cost;
        var cost = new CampaignCost(expense, Math.Max(supply.ConvoyDaily, opening.Daily + daily),
            duration, force.Orders, recruits);
        return pool.TryReserve(forces.Economy.Budget(), goal, plan, cost, opening.Helpers, troops + opening.Soldiers);
    }

    // A future column has no deployment position yet. Share the terrain link with
    // target selection, but read live batteries and field units on every assessment.
    private (int Days, long Credit)? MusterApproach(AttackOrigin origin, MusterNeed need, long strength, long required)
    {
        var target = need.Goal.Place;
        var (land, ship) = origin.Formations;
        var commander = origin.Officers[0];
        uint soldiers = (uint)Math.Min(origin.Potential, forces.Capacity(commander));
        var travel = forces.Rules.Travel(land, ship, soldiers);
        var link = navigation.Connection(origin.Place, target, travel);
        if (link.Status != RouteReachability.Reachable || travel.DailyBudget <= 0) return null;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        int days = (int)((link.Cost + travel.DailyBudget - 1) / travel.DailyBudget);
        var route = navigation.InspectRoute(forces.Owner, order, link.Cells, days);
        required = Math.Max(1, required);
        if (route.Blocker is { } first)
        {
            if (!MayBypass(first, target)) return null;
        }
        else
        {
            var risk = risks.AssessMarch(origin.Place, target.Id, route, land, ship, soldiers, forces.Ability(commander).Leadership);
            long credit = MusterCredit(new(origin, days, risk), need, strength);
            if (credit >= required) return (days, credit);
            if (risk is null) return null;
        }

        // Only a rejected approach can benefit from finding a deployment
        // tile and comparing both sides of a strongpoint.
        if (approaches.Approach(origin, target, route.Blocker) is not { } other) return null;
        long delivered = MusterCredit(other, need, strength);
        return delivered >= required ? (other.Days, delivered) : null;
    }

    // A convoy claims room immediately. Only a confirmed route can cover the
    // shortfall, and the first wave must wait for the last load it actually needs.
    private int? DeliveryDays(int home, long waiting)
    {
        if (waiting <= 0) return 0;
        var loads = new List<(int Days, uint Troops)>();
        foreach (var unit in forces.World.Units)
            if (unit.OwnerId == forces.Owner && CanContribute(unit) &&
                ReturningTo(unit, home) && navigation.OrderDays(unit, unit.EffectiveOrder!) is int days)
                loads.Add((days, unit.Soldiers));
        foreach (var load in loads.OrderBy(l => l.Days))
            if ((waiting -= load.Troops) <= 0) return load.Days;
        return null;
    }

    private OfficerState? TransferFor(SettlementState home, List<int> partners, Assemblies pool) =>
        Staffing.TransferTo(home, forces.Corps.LeaderId, forces.Geography, pool.Donors
            .Where(p => p.Place.Id != home.Id && !pool.Used.Contains(p.Place.Id) && !partners.Contains(p.Place.Id) &&
                p.Defends is null && p.Protected == 0).Select(p => (p.Place, forces.People(p.Place.Id))), forces.Capacity);

    private readonly record struct Supply(uint Recruit, long Cost, long ConvoyDaily, int Days);

    private (long Available, long Days) LocalRecruitment(Post post, long shortage, long money, long upkeep)
    {
        var home = post.Place;
        var account = forces.Economy.Budget();
        if (!forces.Content.AiPolicy.RecruitmentEnabled || home.Kind != SettlementKind.City || home.DraftPopulation == 0 ||
            post.Present == 0 || home.Soldiers >= 500000 ||
            !DomesticWork.RecruitmentFunds(money, account.Food.Balance, account.RationDemand)) return default;
        var people = garrisons.Residents(home).Where(p => !forces.Travelers.Contains(p.Id))
            .Select(forces.Ability).Where(a => a.Leadership >= 35)
            .OrderByDescending(a => DomesticWork.Adjusted(a, DomesticActivity.Recruit)).Take(5).ToArray();
        int batch = DomesticDevelopment.RecruitCount(home, (uint)money, people);
        if (batch == 0) return default;
        long amount = Math.Min(shortage, Math.Min(home.DraftPopulation, money * 10));
        if (home.ConsumesFood)
            amount = FoodSupplyForecast.SustainableRecruitment(home.Soldiers, home.Wounded, (uint)amount, 1,
                account.RecruitmentRations() - upkeep);
        if (amount == 0) return default;
        uint total = (uint)(home.Soldiers + amount);
        int morale = (int)((home.Soldiers * (long)home.Morale + amount * EconomyMath.RecruitMorale(forces.Force.Trust)) / total);
        long rounds = (amount + batch - 1) / batch;
        if (morale < AttackMorale)
        {
            int gain = DomesticDevelopment.TrainingIncrement(total, morale, forces.Force.Trust, people);
            rounds += (AttackMorale - morale + gain - 1) / gain;
        }
        return (amount, rounds * ReinforcementWindow);
    }

    private Supply? Replenish(Post post, long shortage, List<int> partners, Assemblies pool, long money)
    {
        if (shortage <= 0) return new Supply();
        var home = post.Place;
        var local = LocalRecruitment(post, shortage, money, pool.Upkeep);
        long expense = 0;
        int days = 0;
        long daily = 0;
        if (forces.Rules.TransportFormations is { } carrier)
        {
            var pair = (carrier.LandFormationId, carrier.NavalFormationId);
            var donors = pool.Donors.Where(p => p.Place.Id != home.Id && !pool.Used.Contains(p.Place.Id) &&
                    !partners.Contains(p.Place.Id) && p.Place.Soldiers > p.Reserve)
                .Select(p => (Source: p, Days: navigation.TravelEstimate(p.Place, home, pair))).OrderBy(p => p.Days);
            foreach (var (donor, earliest) in donors)
            {
                if (local.Available >= shortage && earliest > local.Days) break;
                if (donor.Place.Soldiers <= donor.Hold()) continue;
                pool.Supplies ??= transport.SupplyPosts();
                var origin = donor.Place;
                var source = pool.Supplies[origin.Id];
                long spare = source.Unreserved;
                if (spare <= 0 || transport.ConvoyOfficer(origin.Id, donor.CommanderId) is not { } officer) continue;
                // Do not plan an offensive around abandoning a friendly outpost.
                long amount = Math.Min(spare, shortage);
                uint load = (uint)Math.Min(amount, Math.Min(ConvoySize, forces.Capacity(officer)));
                if (load == 0 || origin.Kind != SettlementKind.City && load == origin.Soldiers) continue;
                long earliestCompletion = earliest + (amount - 1) / load * ReinforcementWindow;
                if (local.Available >= shortage && earliestCompletion > local.Days) continue;
                var target = pool.Supplies[home.Id];
                if (!transport.WorthShipping(source, target, officer, load, earliest, assembling: true)) continue;

                if (transport.Shipment(origin, home, officer, load) is not { } shipment || shipment.Contested ||
                    source.Front && shipment.Days > ResponseDays ||
                    shipment.Soldiers < MinimumRoutineLoad && shipment.Days > 2 && !transport.StationAt(source, target, officer))
                    continue;
                int trips = (int)((amount + shipment.Soldiers - 1) / shipment.Soldiers);
                int arrival = shipment.Days + (trips - 1) * ReinforcementWindow;
                long cost = trips * shipment.Cost;
                if (expense + cost > money || local.Available >= shortage && arrival > local.Days) continue;
                expense += cost;
                days = Math.Max(days, arrival);
                daily += FoodSupplyForecast.DeploymentExpenditure(origin.Soldiers, shipment.Soldiers, 1, origin.Wounded,
                    origin.ConsumesFood);
                partners.Add(origin.Id);
                shortage -= amount;
                if (shortage == 0) return new(0, expense, daily, days);
            }
        }
        if (local.Available < shortage) return null;
        expense += (shortage + 9) / 10;
        return expense > money ? null : new((uint)shortage, expense, daily, Math.Max((int)local.Days, days));
    }
}
