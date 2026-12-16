using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed record Bid(Objective Goal, AttackOrigin[] Origins, long UpperBound);
    private sealed record Operation(Objective Goal, Assault Plan, long Value);
    private sealed record Reserves(Situation Situation, Dictionary<int, AttackOrigin> Origins, Assemblies Musters)
    {
        internal IEnumerable<AttackOrigin> For(SettlementState target, Objective? mission = null)
        {
            foreach (var origin in Origins.Values)
            {
                if (Musters.Holds(origin.Place.Id, mission, target.Id)) continue;
                var post = Situation.Posts[origin.Place.Id];
                if (Assign(origin, post, target.Id) is { } available) yield return available;
            }
        }
    }

    // A new turn starts with the still active orders, not the last proposal.
    // An accepted replacement takes precedence over an old objective or step.
    private sealed class CampaignTurn
    {
        internal readonly HashSet<int> Occupied = [];
        internal readonly HashSet<int> Handled = [];
        internal readonly List<OriginalAiCampaign> Orders = [];
        internal readonly List<OriginalAiCampaign> Continuing = [];

        internal ImmutableArray<OriginalAiCampaign> Finish(Assemblies assemblies)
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

    private CampaignTurn StartCampaignTurn(Situation situation)
    {
        var turn = new CampaignTurn();
        foreach (var prior in Campaigns)
        {
            if (!situation.Posts.TryGetValue(prior.BaseId, out var post)) continue;
            if (prior.Underway)
            {
                if (prior.FollowOrders(World, Corps) is { } active) turn.Continuing.Add(active);
                continue;
            }
            if (prior.Phase == CampaignPhase.Securing)
            {
                if (Stabilized(post.Place) && post.Threat == 0) continue;
                turn.Orders.Add(prior);
            }
            else if (prior.Phase == CampaignPhase.Regrouping && post.Place.Morale < AttackMorale && post.Threat == 0 &&
                post.Present > 0 && situation.Goals.Any(g => g.Previous == prior && g.Bases.Contains(post)))
                turn.Continuing.Add(prior);
            else continue;
            turn.Occupied.Add(prior.BaseId);
        }
        return turn;
    }

    private void PlanCampaigns(OriginalAiCorpsState strategy, OriginalAiGroup group)
    {
        if (!More || Corps.Delegation is DomesticDelegation) return;
        var situation = Survey(strategy);
        var turn = StartCampaignTurn(situation);
        while (true)
        {
            var origins = ReadyBases(situation, turn.Occupied);
            var assemblies = PlanAssemblies(situation, group, turn, origins);
            var reserves = new Reserves(situation, origins, assemblies);
            if (!More || Corps.Treasury.Money < 500 || origins.Count == 0 || !IssueNext(reserves, group, turn))
            {
                Campaigns = turn.Finish(assemblies);
                return;
            }
            // Re-price only unassigned sources against the actual account and new orders.
        }
    }

    private Dictionary<int, AttackOrigin> ReadyBases(Situation situation, HashSet<int> occupied)
    {
        var free = new Dictionary<int, AttackOrigin>();
        foreach (var home in WorkSources)
        {
            if (occupied.Contains(home.Id) || Origin(home, false) is not { } ready) continue;
            var post = situation.Posts[home.Id];
            if (post.CommanderId is not null) ready = ready with { Spare = Origin(home, false, post) };
            free.Add(home.Id, ready);
        }
        return free;
    }

    private bool IssueNext(Reserves reserves, OriginalAiGroup group, CampaignTurn turn)
    {
        var offers = new List<Bid>();
        foreach (var goal in reserves.Situation.Goals)
        {
            if (turn.Handled.Contains(goal.Place.Id)) continue;
            var origins = goal.Bases.Where(b => !reserves.Musters.Holds(b.Place.Id, goal, goal.Place.Id))
                .Select(b => reserves.Origins.TryGetValue(b.Place.Id, out var origin) ? Assign(origin, b, goal.Place.Id) : null)
                .OfType<AttackOrigin>().ToArray();
            if (origins.Length == 0 || !MayAdvance(goal.Place, origins, goal.Directed)) continue;
            int minDays = origins.Min(o => TravelEstimate(o.Place, goal.Place, o.Formations));
            offers.Add(new(goal, origins, goal.Value - 350L * minDays));
        }
        foreach (var operation in Compare(offers, group, turn.Handled, reserves))
        {
            if (!More) break;
            if (!turn.Handled.Add(operation.Plan.Target.Id)) continue;
            long before = World.Simulation.NextUnitId;
            int accepted = submitted;
            if (!ExecuteAssault(operation.Plan, group, reserves) || submitted == accepted) continue;
            turn.Handled.Add(operation.Goal.Place.Id);
            RecordOrders(operation, before, turn);
            return true;
        }
        return false;
    }

    // A cheap upper bound lets us stop opening routes as soon as no unseen objective
    // can improve the best executable proposal. Only a selected plan rolls for officers.
    private IEnumerable<Operation> Compare(List<Bid> offers, OriginalAiGroup group,
        HashSet<int> handled, Reserves reserves)
    {
        var pending = new PriorityQueue<Operation, (long Cost, int Goal, int Step)>();
        foreach (var tier in offers.GroupBy(b => b.Goal.Directed).OrderByDescending(g => g.Key))
        {
            foreach (var bid in tier.OrderByDescending(b => b.UpperBound).ThenBy(b => b.Goal.Place.Id))
            {
                while (pending.TryPeek(out var best, out _) && best.Value > bid.UpperBound)
                    yield return pending.Dequeue();
                if (handled.Contains(bid.Goal.Place.Id)) continue;
                foreach (var operation in Approaches(bid, group, handled, reserves))
                    pending.Enqueue(operation, (-operation.Value, bid.Goal.Place.Id, operation.Plan.Target.Id));
            }
            while (pending.TryDequeue(out var operation, out _)) yield return operation;
        }
    }

    // A weaker post on the road is a separate first objective. Only a
    // stronger post belonging to the same enemy justifies evaluating a bypass.
    private static bool MayBypass(SettlementState step, SettlementState objective) =>
        step.OwnerId == objective.OwnerId && step.Soldiers > objective.Soldiers;

    private IEnumerable<Operation> Approaches(Bid bid, OriginalAiGroup group,
        HashSet<int> handled, Reserves reserves)
    {
        var goal = bid.Goal;
        var objective = goal.Place;
        Operation Rank(Assault attack, long cost)
        {
            if (reserves.Situation.Goals.Count > 1) cost += HoldingShortfall(attack, reserves);
            return new(goal, attack, Math.Min(bid.UpperBound, goal.Value - cost));
        }

        // A post which cannot reach a distant pass may be the best source for
        // its covering city. Reapply reserves against the actual first objective.
        AttackOrigin[] ForStep(SettlementState site) => reserves.For(site, goal)
            .Where(o => CanStage(o.Place, site, false)).ToArray();
        Assault? Opening(SettlementState site)
        {
            var nearby = ForStep(site);
            if (nearby.Length == 0 || !MayAdvance(site, nearby, false)) return null;
            foreach (var origin in nearby.OrderBy(o => TravelEstimate(o.Place, site, o.Formations)))
            {
                if (AttackTargetAlongRoute(origin.Place, site, out var prefix)?.Id != site.Id) continue;
                return Review(site, nearby, origin, prefix, group, false);
            }
            return null;
        }

        var inspected = new HashSet<int>();
        foreach (var lead in bid.Origins.OrderByDescending(o => o.Potential)
            .ThenBy(o => TravelEstimate(o.Place, objective, o.Formations)).ThenBy(o => o.Place.Id))
        {
            var step = AttackTargetAlongRoute(lead.Place, objective, out var regions);
            if (step is null || handled.Contains(step.Id) || !inspected.Add(step.Id) || !Target(step)) continue;
            bool direct = step.Id == objective.Id;
            if (!direct && MayBypass(step, objective) &&
                !inspected.Contains(objective.Id) &&
                Review(objective, bid.Origins, lead, [], group, goal.Directed, step) is { } bypass)
            {
                inspected.Add(objective.Id);
                yield return Rank(bypass, bypass.Sources.Min(ApproachCost));
            }
            var available = direct ? bid.Origins : ForStep(step);
            var actualLead = direct ? lead : available.FirstOrDefault(o => o.Place.Id == lead.Place.Id) ?? lead;
            var plan = Review(step, available, actualLead, regions, group, direct && goal.Directed);
            if (plan is not null)
            {
                var main = plan.Sources.MaxBy(s => s.Value(Math.Min(s.Origin.Potential, Capacity(s.Origin.Officers[0]))));
                long cost = main is null ? 0 : ApproachCost(main);
                if (direct && step.Kind == SettlementKind.Facility && plan.Support.Total == 0 &&
                    main?.Risk?.Strongest is { Guard: > 0 } exposure &&
                    exposure.Battery.Site is { Kind: SettlementKind.City } cover && cover.OwnerId == step.OwnerId &&
                    cover.Soldiers <= step.Soldiers && !handled.Contains(cover.Id) && inspected.Add(cover.Id) && Target(cover) &&
                    Opening(cover) is { } opening)
                {
                    yield return Rank(opening, cost);
                    cost += exposure.Guard;
                }
                if (!direct) cost += step.Soldiers / 2;
                yield return Rank(plan, cost);
            }
            if (direct && plan?.Sources.Count == bid.Origins.Length) yield break;
        }
    }

    private static long ApproachCost(AttackSource source) =>
        350L * source.Days + (source.Risk?.Loss ?? 0) + (source.Risk?.Opposition ?? 0) / 2;

    private void RecordOrders(Operation operation, long before, CampaignTurn turn)
    {
        var goal = operation.Goal.Place;
        var step = operation.Plan.Target;
        UnitState? main = null, screen = null;
        foreach (var unit in World.Units)
        {
            if (unit.Id < before || !Direct(unit) || unit.ServicePlaceId is not int home) continue;
            turn.Occupied.Add(home);
            if (unit.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } && id != step.Id)
            {
                screen = unit;
                turn.Handled.Add(id);
            }
            else if (main is null || unit.Soldiers > main.Soldiers) main = unit;
        }
        if (main is null && screen is not null)
        {
            main = screen;
            step = engine.GetSettlement(screen.Order!.SettlementId!.Value)!;
        }
        if (main?.ServicePlaceId is not int origin) return;
        bool staging = main.Order is { Kind: MilitaryOrderKind.Return, SettlementId: not null };
        int homeId = staging ? main.Order!.SettlementId!.Value : origin;
        turn.Occupied.Add(homeId);
        if (goal.OwnerId != step.OwnerId) goal = step;
        var phase = main.Order?.Kind switch
        {
            MilitaryOrderKind.Construct => CampaignPhase.Preparing,
            MilitaryOrderKind.Return => CampaignPhase.Gathering,
            _ => CampaignPhase.Advancing
        };
        var post = engine.GetSettlement(homeId)!;
        uint demand = staging ? (uint)Math.Min(post.SoldierCapacity, post.Soldiers +
            World.Units.Where(u => u.Id >= before && Direct(u) && ReturningTo(u, homeId)).Sum(u => (long)u.Soldiers)) : 0;
        var preparation = staging ? new CampaignPreparation(demand, 1, post.Soldiers, 0, 0) : null;
        turn.Orders.Add(new(Owner, corpsId, goal.Id, goal.OwnerId, step.Id, homeId, phase, preparation, World.Clock.DayNumber));
    }
}
