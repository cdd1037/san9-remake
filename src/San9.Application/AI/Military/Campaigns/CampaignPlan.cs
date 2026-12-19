using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed record Reserves(Situation Situation, Dictionary<int, AttackOrigin> Origins, Assemblies Musters)
{
    internal IEnumerable<AttackOrigin> For(SettlementState target, Objective? mission = null)
    {
        foreach (var origin in Origins.Values)
        {
            if (Musters.Holds(origin.Place.Id, mission, target.Id)) continue;
            var post = Situation.Posts[origin.Place.Id];
            if (origin.Against(post, target.Id) is { } available) yield return available;
        }
    }
}

// A new turn starts with the still active orders, not the last proposal.
// An accepted replacement takes precedence over an old objective or step.
internal sealed class CampaignTurn
{
    internal readonly HashSet<int> Occupied = [];
    internal readonly HashSet<int> Handled = [];
    internal readonly List<Campaign> Orders = [];
    internal readonly List<Campaign> Continuing = [];

    internal ImmutableArray<Campaign> Finish(Assemblies assemblies)
    {
        foreach (var prior in Continuing)
        {
            if (Orders.Any(c => c.ObjectiveId == prior.ObjectiveId || c.TargetId == prior.TargetId)) continue;
            Orders.Add(prior);
        }
        foreach (var plan in assemblies.Plans)
            if (!Orders.Any(c => c.ObjectiveId == plan.ObjectiveId || c.TargetId == plan.TargetId)) Orders.Add(plan);
        return [.. Orders];
    }
}

// A source may be earmarked for only one assembly. A better attack can still
// use it, in which case we rebuild the remaining plans from accepted orders.
internal sealed class Assemblies(long money, int limit, long today, HashSet<int> occupied)
{
    internal readonly List<Campaign> Plans = [];
    internal readonly HashSet<int> Used = new(occupied);
    internal Post[] Donors = [];
    internal Dictionary<int, SupplyPost>? Supplies;
    private CampaignCost reserved;
    internal long Money => money - reserved.Funds;
    internal long Upkeep => reserved.Upkeep;
    internal int Slots => limit - reserved.Orders;
    private readonly Dictionary<int, (Objective Goal, long Value)> protectedBases = [];
    private readonly Dictionary<int, long> preparationValues = [];

    internal bool PrefersPreparation(Objective goal, long value) =>
        preparationValues.TryGetValue(goal.Place.Id, out long preparation) && preparation > value;

    internal bool TryReserve(EconomicAccount account, Objective goal, Campaign plan, CampaignCost cost,
        List<int> sources, long soldiers)
    {
        var together = reserved.Together(cost);
        if (together.Orders > limit || !together.Covered(account)) return false;
        long deficit = plan.Preparation!.RequiredGarrison - plan.Preparation.Mustered;
        long delay = Math.Max(0, today - plan.ProgressDay);
        // The final reinforcement window pays for fighting, not for reaching the target.
        int days = Math.Max(0, cost.Days - ReinforcementWindow);
        long value = (goal.AfterDays(days, soldiers) - deficit) * ReinforcementWindow / (ReinforcementWindow + delay);
        if (!goal.Worthwhile(value)) return false;
        reserved = together;
        Plans.Add(plan);
        Used.UnionWith(sources);
        Used.Add(plan.BaseId);
        preparationValues.Add(goal.Place.Id, value);
        if (value > 0)
        {
            protectedBases.Add(plan.BaseId, (goal, value));
            foreach (int source in sources) protectedBases.Add(source, (goal, value));
        }
        return true;
    }

    internal bool Holds(int home, Objective? alternative, int target, long? score = null)
    {
        if (!protectedBases.TryGetValue(home, out var prior) || target == prior.Goal.Place.Id) return false;
        if (alternative is null) return true;
        return alternative != prior.Goal && !alternative.Directed &&
            alternative.Place is not { Kind: SettlementKind.City, Soldiers: 0 } &&
            alternative.Previous is not { Phase: CampaignPhase.Advancing or CampaignPhase.Besieging } &&
            prior.Value > (score ?? alternative.Value);
    }
}

internal sealed class AssaultOpening(int slots, long money)
{
    internal readonly List<int> Helpers = [];
    internal int Slots = slots;
    internal long Money = money;
    internal long Strength, Soldiers, Daily;
    internal int Earliest = int.MaxValue, Latest;

    internal bool Fits(int days) =>
        Math.Max(days, Latest) - Math.Min(days, Earliest) <= ReinforcementWindow + MaxDepartureDelay;

    internal void Add(SettlementState home, StrengthEstimate support, long strength, int days, long credit)
    {
        Helpers.Add(home.Id);
        Strength += credit;
        Soldiers += strength;
        Money -= support.Cost;
        Slots -= support.Teams;
        Latest = Math.Max(Latest, days);
        Earliest = Math.Min(Earliest, days);
        Daily += FoodSupplyForecast.DeploymentExpenditure(home.Soldiers, (uint)strength, 1,
            home.Wounded, home.ConsumesFood);
    }
}
