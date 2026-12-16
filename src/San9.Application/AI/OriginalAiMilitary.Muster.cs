using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // A trained city short of less than one routine shipment can use normal
    // staffing and supply. A persistent emergency still takes precedence.
    internal static bool Stabilized(SettlementState place) => place.Morale >= AttackMorale &&
        (place.Soldiers >= MinimumAttack(place) || place.Kind == SettlementKind.City &&
            MinimumAttack(place) - place.Soldiers < MinimumRoutineLoad);

    // A source may be earmarked for only one assembly. A better attack can still
    // use it, in which case we rebuild the remaining plans from accepted orders.
    private sealed class Assemblies(long money, int limit, long today, HashSet<int> occupied)
    {
        internal readonly List<OriginalAiCampaign> Plans = [];
        internal readonly HashSet<int> Used = new(occupied);
        internal Post[] Donors = [];
        internal Dictionary<int, SupplyPost>? Supplies;
        private CampaignCost reserved;
        internal long Money => money - reserved.Funds;
        internal long Upkeep => reserved.Upkeep;
        internal int Slots => limit - reserved.Orders;
        private readonly Dictionary<int, (Objective Goal, long Value)> protectedBases = [];

        internal bool TryReserve(EconomicAccount account, Objective goal, OriginalAiCampaign plan, CampaignCost cost,
            IEnumerable<int> sources)
        {
            var together = reserved.Together(cost);
            if (together.Orders > limit || !together.Covered(account)) return false;
            reserved = together;
            Plans.Add(plan);
            Used.UnionWith(sources);
            Used.Add(plan.BaseId);
            long deficit = plan.Preparation!.RequiredGarrison - plan.Preparation.Mustered;
            long delay = Math.Max(0, today - plan.ProgressDay);
            long value = (goal.Value - deficit) * ReinforcementWindow / (ReinforcementWindow + delay);
            if (value > 0) protectedBases.Add(plan.BaseId, (goal, value));
            return true;
        }

        internal bool Holds(int home, Objective? alternative, int target)
        {
            if (!protectedBases.TryGetValue(home, out var prior) || target == prior.Goal.Place.Id) return false;
            if (alternative is null) return true;
            return alternative != prior.Goal && !alternative.Directed &&
                alternative.Place is not { Kind: SettlementKind.City, Soldiers: 0 } &&
                alternative.Previous is not { Phase: CampaignPhase.Advancing or CampaignPhase.Besieging } &&
                prior.Value > alternative.Value;
        }
    }

    private Assemblies PlanAssemblies(Situation situation, OriginalAiGroup group, CampaignTurn turn,
        IReadOnlyDictionary<int, AttackOrigin> origins)
    {
        if (situation.Goals.Count == 0 || Corps.Treasury.Money < 500)
            return new(0, 0, World.Clock.DayNumber, turn.Occupied);
        var result = new Assemblies(OffensiveFunds, limit, World.Clock.DayNumber, turn.Occupied);
        bool Available(Post post) => post.Threat == 0 && !result.Used.Contains(post.Place.Id) &&
            post.Place.ConfusionDaysRemaining == 0 && !IsAttackDestination(post.Place.Id) &&
            engine.CanStartSettlementWork(post.Place.Id);
        result.Donors = situation.Posts.Values.Where(b => Available(b) && b.Staff > 0).ToArray();
        foreach (var goal in situation.Goals)
        {
            if (result.Slots == 0) break;
            var target = goal.Place;
            if (turn.Handled.Contains(target.Id) || goal.Committed > 0 ||
                turn.Continuing.Any(c => c.ObjectiveId == target.Id || c.TargetId == target.Id)) continue;
            // Check local candidates before timing the defender's returning units.
            var bases = goal.Bases.Where(b => b.Staff > 0 && Available(b)).ToArray();
            if (bases.Length == 0) continue;
            var policy = PolicyFor(target, group);
            long defense = Defense(target);
            var need = new MusterNeed(goal, policy, defense * policy.AdvantagePercent / 100 + 1, policy.MinimumWave(defense));
            var ready = new List<AttackOrigin>();
            foreach (var post in bases)
            {
                if (origins.TryGetValue(post.Place.Id, out var origin) &&
                    Assign(origin, post, target.Id) is { } source) ready.Add(source);
            }
            if (ready.Sum(o => o.Potential) >= need.Total) continue;

            foreach (var post in bases.OrderByDescending(b => b.Place.Id == goal.Previous?.BaseId)
                .ThenByDescending(b => b.Place.Soldiers + b.Incoming - b.Hold(target.Id))
                .ThenBy(b => b.Place.Id))
            {
                if (TryAssemble(need, post, ready, result)) break;
            }
        }
        return result;
    }

    private sealed record MusterNeed(Objective Goal, AssaultPolicy Policy, long Total, long First);

    private sealed class Opening(int slots, long money)
    {
        internal readonly List<int> Helpers = [];
        internal int Slots = Math.Min(MaximumWaveSize, slots);
        internal long Money = money;
        internal long Strength, Daily;
        internal int Earliest = int.MaxValue, Latest;

        internal bool Fits(int days) =>
            Math.Max(days, Latest) - Math.Min(days, Earliest) <= ReinforcementWindow + 9;
    }

    private long MusterCredit(AttackSource march, MusterNeed need, long soldiers)
    {
        long credit = MarchCredit(march.Origin.Place, need.Goal.Place, soldiers, march.Days, need.Goal.Directed);
        if (march.Risk is not { } risk) return credit;
        var exposure = new WaveExposure();
        exposure.Add(risk, 0, credit);
        return exposure.EffectiveCredit(credit, need.Policy);
    }

    // Reserve one slot for the base being prepared. A supporting post contributes
    // only troops with a reachable approach in the same arrival window.
    private Opening Partners(MusterNeed need, SettlementState home, List<AttackOrigin> ready, Assemblies pool)
    {
        var opening = new Opening(pool.Slots, pool.Money);
        if (opening.Slots < 2 || ready.Count == 0) return opening;
        foreach (var other in ready.OrderByDescending(o => o.Potential))
        {
            long missing = need.Total - opening.Strength - MinimumAttack(home);
            if (opening.Slots <= 1 || missing <= 0) break;
            if (other.Place.Id == home.Id) continue;
            var support = CommandStrength(other.Place, other.Officers, other.Formations, opening.Slots - 1, opening.Money,
                Math.Min(other.Potential, missing));
            long strength = Math.Min(other.Potential, support.First);
            if (strength < MinimumAttack(other.Place) || MusterApproach(other, need, strength, 1) is not { } march ||
                !opening.Fits(march.Days)) continue;
            opening.Helpers.Add(other.Place.Id);
            opening.Strength += march.Credit;
            opening.Money -= support.Cost;
            opening.Slots -= support.Teams;
            opening.Latest = Math.Max(opening.Latest, march.Days);
            opening.Earliest = Math.Min(opening.Earliest, march.Days);
            opening.Daily += FoodSupplyForecast.DeploymentExpenditure(other.Place.Soldiers, (uint)strength, 1,
                other.Place.Wounded, other.Place.ConsumesFood);
        }
        return opening;
    }

    private sealed record MusterForce(AttackOrigin Lead, int Staff, long Cost, int TransferDays, int Orders);

    private MusterForce? Organize(Post post, MusterNeed need, Opening opening, long troops, Assemblies pool)
    {
        var home = post.Place;
        int? keep = post.ThreatId == need.Goal.Place.Id ? null : post.CommanderId;
        // Acted officers can be ready next turn. A journey reserves a vacancy,
        // but progress is observed only after the officer arrives.
        var staff = Commanders(Observe(home).Officers.Where(p => p.Id != keep));
        if (staff.Length == 0 || Basic([staff[0]], money: opening.Money) is not { } pair) return null;
        // Existing reserves count toward overall strength. Do not raise a new
        // shipment for reserves that cannot be put to use in time.
        bool reinforced = home.Soldiers + post.Incoming < post.Hold(need.Goal.Place.Id) + troops;
        long requested = reinforced ? troops : Math.Max(MinimumAttack(home), need.First - opening.Strength);
        StrengthEstimate Estimate() => CommandStrength(home, staff, pair, opening.Slots, opening.Money,
            requested, followUp: reinforced);
        bool Enough(StrengthEstimate strength) => strength.First + opening.Strength >= need.First && strength.Depth >= requested;

        var force = Estimate();
        int transferDays = 0, requiredStaff = 0;
        if (!Enough(force))
        {
            if (staff.Length > 2 * MaximumWaveSize || TransferFor(home, opening.Helpers, pool) is not { } transfer ||
                engine.GetSettlement(transfer.SettlementId!.Value) is not { } donor) return null;
            staff = Commanders(staff.Append(transfer));
            if (Basic([staff[0]], money: opening.Money) is not { } afterTransfer) return null;
            pair = afterTransfer;
            force = Estimate();
            if (!Enough(force)) return null;
            requiredStaff = staff.Length;
            transferDays = Geography.JourneyDays(donor, home);
            opening.Helpers.Add(donor.Id);
        }
        int target = Math.Max(force.Teams + 1, requiredStaff) + (keep.HasValue ? 1 : 0);
        var origin = new AttackOrigin(home, staff, post.Hold(need.Goal.Place.Id), pair, Math.Min(troops, force.First));
        int helpers = Math.Min(MaximumWaveSize, pool.Slots) - opening.Slots;
        return new(origin, target, force.Cost, transferDays, helpers + Math.Min(force.Teams, opening.Slots));
    }

    private bool TryAssemble(MusterNeed need, Post post, List<AttackOrigin> ready, Assemblies pool)
    {
        var home = post.Place;
        var goal = need.Goal;
        var opening = Partners(need, home, ready, pool);
        long troops = Math.Max(MinimumAttack(home), Math.Max(need.Total, need.First) - opening.Strength);
        long required = post.Hold(goal.Place.Id) + troops;
        if (required > home.SoldierCapacity - (long)home.Wounded ||
            Organize(post, need, opening, troops, pool) is not { } force) return false;
        if (home.Soldiers >= required && home.Morale >= AttackMorale && post.Present >= force.Staff) return false;
        long shortage = required - home.Soldiers - post.Incoming;
        if (Replenish(post, shortage, opening.Helpers, pool, opening.Money - force.Cost) is not { } supply ||
            MusterApproach(force.Lead, need, force.Lead.Potential, need.First - opening.Strength) is not { } march) return false;
        if (!opening.Fits(march.Days))
            return TryAssemble(need, post, [], pool);

        var prior = goal.Previous is { Preparing: true } old && old.BaseId == home.Id ? old : null;
        var preparation = CampaignPreparation.Require(home, post.Present, (uint)required, force.Staff, supply.Recruit, prior?.Preparation);
        // Only ReviewCampaigns measures changes against the previous requirement.
        var phase = post.Incoming > 0 && home.Soldiers < required ? CampaignPhase.Gathering : CampaignPhase.Preparing;
        var plan = new OriginalAiCampaign(Owner, corpsId, goal.Place.Id, goal.Place.OwnerId, goal.Place.Id,
            home.Id, phase, preparation, prior?.ProgressDay ?? World.Clock.DayNumber);
        // New recruits draw rations through both phases. Convoys and the
        // resulting assault are sequential, so reserve only their peak increment.
        long recruits = FoodSupplyForecast.ReinforcementExpenditure(home.Soldiers, supply.Recruit, 1,
            home.Wounded, home.ConsumesFood);
        long daily = FoodSupplyForecast.DeploymentExpenditure((uint)Math.Max(required, home.Soldiers),
            (uint)force.Lead.Potential, 1, home.Wounded, home.ConsumesFood);
        int duration = Math.Max(force.TransferDays, supply.Days) + Math.Max(march.Days, opening.Latest) + ReinforcementWindow;
        long expense = pool.Money - opening.Money + force.Cost + supply.Cost;
        var cost = new CampaignCost(expense, Math.Max(supply.ConvoyDaily, opening.Daily + daily),
            duration, force.Orders, recruits);
        return pool.TryReserve(Economy.Budget(), goal, plan, cost, opening.Helpers);
    }
}
