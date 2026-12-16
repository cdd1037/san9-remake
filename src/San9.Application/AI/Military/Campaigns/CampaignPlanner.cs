using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    AssaultEstimate estimates, MarchApproach approaches, FrontPlanner fronts, MusterPlanner muster,
    AttackSources sources, AssaultPlanner assaults, AiRandom random)
{
    private AttackOrigin[] Origins() => forces.WorkSources.Select(s => sources.ForCampaign(s)).OfType<AttackOrigin>().ToArray();

    private SettlementState[] BarbarianObjectives(int city, AttackOrigin[] local, AiCorpsState strategy)
    {
        var geography = forces.Geography;
        var nearby = forces.Related(city).Concat(local.SelectMany(o => geography.Neighbors(o.Place.Id))
            .Select(p => forces.GetSettlement(p.Id)).OfType<SettlementState>())
            .DistinctBy(s => s.Id).Where(s => forces.Target(s) && s.Facility?.BuilderUnitId is null &&
                local.Any(o => forces.CanStage(o.Place, s, s.Id == strategy.TargetSettlementId))).ToArray();
        int Chance(int owner)
        {
            int relation = forces.World.Relations.FirstOrDefault(r => r.FirstId == Math.Min(forces.Owner, owner) &&
                r.SecondId == Math.Max(forces.Owner, owner))?.Value ?? 50;
            int hostility = Math.Max(0, 89 - relation);
            return hostility * hostility / 100;
        }
        return nearby.Where(s => s.OwnerId is int owner && (s.Kind == SettlementKind.City
            ? random.Percent(Chance(owner)) : s.Soldiers >= 50000 && random.Percent(40)))
            .OrderByDescending(s => s.Soldiers).ToArray();
    }

    internal void Attack(AiState state, AiCorpsState strategy)
    {
        var group = state.Forces.FirstOrDefault(f => f.ForceId == forces.Owner)?.Group ?? AiGroup.Unassigned;
        if (!forces.Force.IsBarbarian)
        {
            PlanCampaigns(strategy, group);
            return;
        }
        if (!orders.More || forces.Corps.Treasury.Money < 500) return;
        var origins = Origins();
        var cities = origins.GroupBy(o => forces.City(o.Place.Id)).OrderByDescending(g => g.Sum(o => o.Potential))
            .Select(g => g.Key).ToArray();
        foreach (int city in cities)
        {
            if (!orders.More || forces.Corps.Treasury.Money < 500) break;
            var local = origins.Where(o => forces.City(o.Place.Id) == city).ToArray();
            if (local.Length == 0) continue;
            var before = forces.World;
            var evaluated = new HashSet<int>();
            bool issued = false;
            foreach (var objective in BarbarianObjectives(city, local, strategy))
            {
                if (!orders.More) break;
                if (evaluated.Contains(objective.Id)) continue;
                bool directed = objective.Id == strategy.TargetSettlementId;
                if (!estimates.MayAdvance(objective, origins, directed)) continue;
                // A blocked first approach need not suppress a nearby harbor's independent route.
                foreach (var origin in local.Where(o => forces.CanStage(o.Place, objective, directed))
                    .OrderByDescending(o => o.Potential).ThenBy(o => navigation.TravelEstimate(o.Place, objective, o.Formations)).Take(2))
                {
                    var target = approaches.AttackTargetAlongRoute(origin.Place, objective, out var regions);
                    if (target is null || !evaluated.Add(target.Id)) continue;
                    issued = assaults.Review(target, origins, origin, regions, group, target.Id == strategy.TargetSettlementId)
                        is { } plan && assaults.ExecuteAssault(plan, group);
                    if (issued || !orders.More || target.Id == objective.Id) break;
                }
                if (issued) break;
            }
            if (!ReferenceEquals(before, forces.World) && orders.More) origins = Origins();
        }
    }

    private sealed record Bid(Objective Goal, AttackOrigin[] Origins, long UpperBound);

    private sealed record Operation(Objective Goal, Assault Plan, long Value);

    private CampaignTurn StartCampaignTurn(Situation situation)
    {
        var turn = new CampaignTurn();
        foreach (var prior in orders.Campaigns)
        {
            if (!situation.Posts.TryGetValue(prior.BaseId, out var post)) continue;
            if (prior.Underway)
            {
                if (prior.FollowOrders(forces.World, forces.Corps) is { } active) turn.Continuing.Add(active);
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

    private void PlanCampaigns(AiCorpsState strategy, AiGroup group)
    {
        if (!orders.More || forces.Corps.Delegation is DomesticDelegation) return;
        var situation = fronts.Survey(strategy);
        var turn = StartCampaignTurn(situation);
        while (true)
        {
            var origins = ReadyBases(situation, turn.Occupied);
            var assemblies = muster.PlanAssemblies(situation, group, turn, origins);
            var reserves = new Reserves(situation, origins, assemblies);
            if (!orders.More || forces.Corps.Treasury.Money < 500 || origins.Count == 0 || !IssueNext(reserves, group, turn))
            {
                orders.Campaigns = turn.Finish(assemblies);
                return;
            }
            // Re-price only unassigned sources against the actual account and new orders.
        }
    }

    private Dictionary<int, AttackOrigin> ReadyBases(Situation situation, HashSet<int> occupied)
    {
        var free = new Dictionary<int, AttackOrigin>();
        foreach (var home in forces.WorkSources)
        {
            if (occupied.Contains(home.Id) || sources.ForCampaign(home) is not { } ready) continue;
            var post = situation.Posts[home.Id];
            if (post.CommanderId is not null) ready = ready with { Spare = sources.ForCampaign(home, post) };
            free.Add(home.Id, ready);
        }
        return free;
    }

    private bool IssueNext(Reserves reserves, AiGroup group, CampaignTurn turn)
    {
        var offers = new List<Bid>();
        foreach (var goal in reserves.Situation.Goals)
        {
            if (turn.Handled.Contains(goal.Place.Id)) continue;
            var origins = goal.Bases.Where(b => !reserves.Musters.Holds(b.Place.Id, goal, goal.Place.Id))
                .Select(b => reserves.Origins.TryGetValue(b.Place.Id, out var origin) ? FrontPlanner.Assign(origin, b, goal.Place.Id) : null)
                .OfType<AttackOrigin>().ToArray();
            if (origins.Length == 0 || !estimates.MayAdvance(goal.Place, origins, goal.Directed)) continue;
            int minDays = origins.Min(o => navigation.TravelEstimate(o.Place, goal.Place, o.Formations));
            offers.Add(new(goal, origins, goal.Value - 350L * minDays));
        }
        foreach (var operation in Compare(offers, group, turn.Handled, reserves))
        {
            if (!orders.More) break;
            if (!turn.Handled.Add(operation.Plan.Target.Id)) continue;
            long before = forces.World.Simulation.NextUnitId;
            int accepted = orders.Submitted;
            if (!assaults.ExecuteAssault(operation.Plan, group, reserves) || orders.Submitted == accepted) continue;
            turn.Handled.Add(operation.Goal.Place.Id);
            RecordOrders(operation, before, turn);
            return true;
        }
        return false;
    }

    // A cheap upper bound lets us stop opening routes as soon as no unseen objective
    // can improve the best executable proposal. Only a selected plan rolls for officers.
    private IEnumerable<Operation> Compare(List<Bid> offers, AiGroup group,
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

    private IEnumerable<Operation> Approaches(Bid bid, AiGroup group,
        HashSet<int> handled, Reserves reserves)
    {
        var goal = bid.Goal;
        var objective = goal.Place;
        Operation Rank(Assault attack, long cost)
        {
            if (reserves.Situation.Goals.Count > 1) cost += estimates.HoldingShortfall(attack, reserves);
            return new(goal, attack, Math.Min(bid.UpperBound, goal.Value - cost));
        }

        // A post which cannot reach a distant pass may be the best source for
        // its covering city. Reapply reserves against the actual first objective.
        AttackOrigin[] ForStep(SettlementState site) => reserves.For(site, goal)
            .Where(o => forces.CanStage(o.Place, site, false)).ToArray();
        Assault? Opening(SettlementState site)
        {
            var nearby = ForStep(site);
            if (nearby.Length == 0 || !estimates.MayAdvance(site, nearby, false)) return null;
            foreach (var origin in nearby.OrderBy(o => navigation.TravelEstimate(o.Place, site, o.Formations)))
            {
                if (approaches.AttackTargetAlongRoute(origin.Place, site, out var prefix)?.Id != site.Id) continue;
                return assaults.Review(site, nearby, origin, prefix, group, false);
            }
            return null;
        }

        var inspected = new HashSet<int>();
        foreach (var lead in bid.Origins.OrderByDescending(o => o.Potential)
            .ThenBy(o => navigation.TravelEstimate(o.Place, objective, o.Formations)).ThenBy(o => o.Place.Id))
        {
            var step = approaches.AttackTargetAlongRoute(lead.Place, objective, out var regions);
            if (step is null || handled.Contains(step.Id) || !inspected.Add(step.Id) || !forces.Target(step)) continue;
            bool direct = step.Id == objective.Id;
            if (!direct && MusterPlanner.MayBypass(step, objective) &&
                !inspected.Contains(objective.Id) &&
                assaults.Review(objective, bid.Origins, lead, [], group, goal.Directed, step) is { } bypass)
            {
                inspected.Add(objective.Id);
                yield return Rank(bypass, bypass.Sources.Min(ApproachCost));
            }
            var available = direct ? bid.Origins : ForStep(step);
            var actualLead = direct ? lead : available.FirstOrDefault(o => o.Place.Id == lead.Place.Id) ?? lead;
            var plan = assaults.Review(step, available, actualLead, regions, group, direct && goal.Directed);
            if (plan is not null)
            {
                var main = plan.Sources.MaxBy(s => s.Value(Math.Min(s.Origin.Potential, forces.Capacity(s.Origin.Officers[0]))));
                long cost = main is null ? 0 : ApproachCost(main);
                if (direct && step.Kind == SettlementKind.Facility && plan.Support.Total == 0 &&
                    main?.Risk?.Strongest is { Guard: > 0 } exposure &&
                    exposure.Battery.Site is { Kind: SettlementKind.City } cover && cover.OwnerId == step.OwnerId &&
                    cover.Soldiers <= step.Soldiers && !handled.Contains(cover.Id) && inspected.Add(cover.Id) && forces.Target(cover) &&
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
        foreach (var unit in forces.World.Units)
        {
            if (unit.Id < before || !forces.Direct(unit) || unit.ServicePlaceId is not int home) continue;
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
            step = forces.GetSettlement(screen.Order!.SettlementId!.Value)!;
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
        var post = forces.GetSettlement(homeId)!;
        uint demand = staging ? (uint)Math.Min(post.SoldierCapacity, post.Soldiers +
            forces.World.Units.Where(u => u.Id >= before && forces.Direct(u) && ReturningTo(u, homeId)).Sum(u => (long)u.Soldiers)) : 0;
        var preparation = staging ? new CampaignPreparation(demand, 1, post.Soldiers, 0, 0) : null;
        turn.Orders.Add(new(forces.Owner, forces.CorpsId, goal.Id, goal.OwnerId, step.Id, homeId, phase, preparation, forces.World.Clock.DayNumber));
    }
}
