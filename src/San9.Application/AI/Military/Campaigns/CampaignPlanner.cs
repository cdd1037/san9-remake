using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    AssaultEstimate estimates, MarchApproach approaches, FrontPlanner fronts, MusterPlanner muster, ForwardPlanner forward,
    AttackSources sources, AssaultPlanner assaults, CampaignScheduler scheduler, AiRandom random)
{
    private AttackOrigin[] Origins() => forces.WorkSources.Select(s => sources.ForCampaign(s)).OfType<AttackOrigin>().ToArray();

    private SettlementState[] BarbarianObjectives(AttackOrigin[] local, AiCorpsState strategy)
    {
        var nearby = local.SelectMany(o => forces.Objectives(o.Place, strategy.TargetSettlementId)).DistinctBy(s => s.Id);
        int Chance(int owner)
        {
            int relation = forces.World.Relations.FirstOrDefault(r => r.FirstId == Math.Min(forces.Owner, owner) &&
                r.SecondId == Math.Max(forces.Owner, owner))?.Value ?? 50;
            int hostility = Math.Max(0, 89 - relation);
            return hostility * hostility / 100;
        }
        var controls = forces.World.Simulation.Controls;
        return nearby.Where(s => s.OwnerId is int owner && (controls.Any(c => c.ForceId == owner && c.Kind == ControllerKind.Player)
            ? random.Percent(Chance(owner)) : s.Soldiers >= 50000 && random.Percent(40)))
            .OrderByDescending(s => s.Soldiers).ToArray();
    }

    internal void Attack(AiState state, AiCorpsState strategy, bool continuationOnly)
    {
        var group = state.Forces.FirstOrDefault(f => f.ForceId == forces.Owner)?.Group ?? AiGroup.Unassigned;
        if (!forces.Force.IsBarbarian)
        {
            PlanCampaigns(strategy, group, continuationOnly);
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
            foreach (var objective in BarbarianObjectives(local, strategy))
            {
                if (!orders.More) break;
                if (evaluated.Contains(objective.Id)) continue;
                bool directed = objective.Id == strategy.TargetSettlementId;
                if (!estimates.MayAdvance(objective, origins, directed, group)) continue;
                // A blocked first approach need not suppress a nearby harbor's independent route.
                foreach (var origin in local.Where(o => forces.CanStage(o.Place, objective, directed))
                    .OrderByDescending(o => o.Potential).ThenBy(o => navigation.TravelEstimate(o.Place, objective, o.Formations)).Take(2))
                {
                    var target = approaches.AttackTargetAlongRoute(origin.Place, objective, out var regions);
                    if (target is null || !evaluated.Add(target.Id)) continue;
                    issued = assaults.Review(target, origins, origin, regions, group, target.Id == strategy.TargetSettlementId)
                        is { } plan && (plan.Build is { } build ? orders.Send(build.Command) :
                        scheduler.Review(plan, null) is { } proposal && scheduler.Send(proposal.Ready));
                    if (issued || !orders.More || target.Id == objective.Id) break;
                }
                if (issued) break;
            }
            if (!ReferenceEquals(before, forces.World) && orders.More) origins = Origins();
        }
    }

    private sealed record Bid(Objective Goal, AttackOrigin[] Origins, Post[] Stops, long UpperBound);

    private sealed record Operation(Objective Goal, SettlementState Target, long Value, Assault? Attack,
        ForwardPlan? Staging = null, CampaignScheduler.Proposal? Proposal = null);

    private CampaignTurn StartCampaignTurn(Situation situation)
    {
        var turn = new CampaignTurn();
        turn.Handled.UnionWith(orders.AbandonedTargets);
        foreach (var prior in orders.Campaigns)
        {
            if (!situation.Posts.TryGetValue(prior.BaseId, out var post)) continue;
            if (prior.Underway)
            {
                if (prior.FollowOrders(forces.World, forces.Corps) is { } active) turn.Continuing.Add(active);
                continue;
            }
            if (prior.Phase == CampaignPhase.Gathering && post.Incoming > 0 &&
                prior.Preparation is { } needs && post.Place.Soldiers < needs.RequiredGarrison &&
                forces.World.Units.Any(u => forces.Direct(u) && u.EffectiveOrder is
                    { Kind: MilitaryOrderKind.Return, SettlementId: int home } && home == prior.BaseId))
                turn.Continuing.Add(prior);
            else if (prior.Phase == CampaignPhase.Securing)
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

    private void PlanCampaigns(AiCorpsState strategy, AiGroup group, bool continuationOnly)
    {
        if (!orders.More || forces.Corps.Delegation is DomesticDelegation) return;
        var situation = fronts.Survey(strategy);
        var turn = StartCampaignTurn(situation);
        for (int i = 0; i < turn.Continuing.Count; i++)
        {
            var prior = turn.Continuing[i];
            if (prior.Pending.IsEmpty) continue;
            int accepted = orders.Submitted;
            long before = forces.World.Simulation.NextUnitId;
            var pending = scheduler.Resume(prior, situation, group);
            turn.Continuing[i] = prior.WithDepartures(pending, forces.World, before);
            turn.Handled.Add(prior.ObjectiveId);
            turn.Handled.Add(prior.TargetId);
            foreach (var part in prior.Pending) turn.Occupied.Add(part.HomeId);
            foreach (var reserve in prior.Reserves) turn.Occupied.Add(reserve.HomeId);
            if (orders.Submitted != accepted) situation = fronts.Survey(strategy);
        }
        if (continuationOnly)
        {
            orders.Campaigns = [.. orders.Campaigns.Select(c => c.Pending.IsEmpty ? c :
                turn.Continuing.FirstOrDefault(a => a.ObjectiveId == c.ObjectiveId)).OfType<Campaign>()];
            return;
        }
        while (true)
        {
            var origins = ReadyBases(turn.Occupied);
            var assemblies = muster.PlanAssemblies(situation, group, turn, origins);
            var reserves = new Reserves(situation, origins, assemblies);
            if (!orders.More || origins.Count == 0 || !IssueNext(reserves, group, turn))
            {
                orders.Campaigns = turn.Finish(assemblies);
                return;
            }
            // Committed troops now pin different threats. Rebuild the shared picture
            // before pricing the free bases or reserving tomorrow's reinforcements.
            situation = fronts.Survey(strategy);
        }
    }

    private Dictionary<int, AttackOrigin> ReadyBases(HashSet<int> occupied)
    {
        var free = new Dictionary<int, AttackOrigin>();
        foreach (var home in forces.WorkSources)
        {
            if (occupied.Contains(home.Id) || sources.ForCampaign(home) is not { } ready) continue;
            free.Add(home.Id, ready);
        }
        return free;
    }

    private bool IssueNext(Reserves reserves, AiGroup group, CampaignTurn turn)
    {
        var offers = new List<Bid>();
        foreach (var goal in reserves.Situation.Goals)
        {
            if (turn.Handled.Contains(goal.Place.Id) || !goal.Worthwhile(goal.Value)) continue;
            var origins = goal.Bases.Where(b => !reserves.Musters.Holds(b.Place.Id, goal, goal.Place.Id))
                .Select(b => reserves.Origins.TryGetValue(b.Place.Id, out var origin) ? origin.Against(b, goal.Place.Id) : null)
                .OfType<AttackOrigin>().ToArray();
            if (origins.Length > 0 && !estimates.MayAdvance(goal.Place, origins, goal.Directed, group)) origins = [];
            var stops = forward.Stops(goal, reserves, turn).ToArray();
            if (origins.Length == 0 && stops.Length == 0) continue;
            int minDays = origins.Length == 0 ? int.MaxValue :
                origins.Min(o => navigation.TravelEstimate(o.Place, goal.Place, o.Formations));
            // A forward approach cannot attack before the next order window.
            if (stops.Length > 0) minDays = Math.Min(minDays, ReinforcementWindow);
            long upper = goal.AfterDays(minDays);
            if (goal.Worthwhile(upper) && !reserves.Musters.PrefersPreparation(goal, upper))
                offers.Add(new(goal, origins, stops, upper));
        }
        foreach (var operation in Compare(offers, group, turn.Handled, reserves))
        {
            if (!orders.More) break;
            if (turn.Handled.Contains(operation.Target.Id) || turn.Handled.Contains(operation.Goal.Place.Id)) continue;
            long before = forces.World.Simulation.NextUnitId;
            int accepted = orders.Submitted;
            // A failed deployment preview may still fall back to the direct order.
            if (operation.Staging is null) turn.Handled.Add(operation.Target.Id);
            CampaignScheduler.Proposal? sent = null;
            if (operation.Staging is { } stage) forward.Launch(stage);
            else if (operation.Attack?.Build is { } build) orders.Send(build.Command);
            else if (operation.Proposal is { } proposal && scheduler.Send(proposal.Ready)) sent = proposal;
            if (orders.Submitted == accepted) continue;
            turn.Handled.Add(operation.Target.Id);
            turn.Handled.Add(operation.Goal.Place.Id);
            if (operation.Staging is { } staging) turn.Occupied.UnionWith(staging.Partners);
            if (sent is not null)
            {
                foreach (var departure in sent.Pending) turn.Occupied.Add(departure.HomeId);
                foreach (var reserve in sent.Reserves) turn.Occupied.Add(reserve.HomeId);
            }
            RecordOrders(operation, before, turn, sent);
            return true;
        }
        return false;
    }

    // A cheap upper bound lets us stop opening routes as soon as no unseen objective
    // can improve the best executable proposal. Only a selected plan rolls for officers.
    private IEnumerable<Operation> Compare(List<Bid> offers, AiGroup group,
        HashSet<int> handled, Reserves reserves)
    {
        var pending = new PriorityQueue<Operation, (long Cost, int Goal, int Step, bool Direct)>();
        void Offer(Operation op)
        {
            if (op.Goal.Worthwhile(op.Value) && !reserves.Musters.PrefersPreparation(op.Goal, op.Value))
                pending.Enqueue(op, (-op.Value, op.Goal.Place.Id, op.Target.Id, op.Staging is null));
        }

        // Price a finalist again after choosing real formations. A slower or
        // smaller plan must still beat the next objective before any order leaves.
        IEnumerable<Operation> Finalists(long bound)
        {
            while (orders.More && pending.TryPeek(out var best, out _) && best.Value > bound)
            {
                pending.Dequeue();
                if (handled.Contains(best.Target.Id) || handled.Contains(best.Goal.Place.Id)) continue;
                if (best.Attack is { Build: null } attack && best.Proposal is null)
                {
                    if (scheduler.Review(attack, reserves) is not { } proposal) continue;
                    long price = Price(best.Goal, attack, reserves, proposal.Contact, proposal.Omitted);
                    best = best with { Proposal = proposal };
                    if (price < best.Value)
                    {
                        Offer(best with { Value = price });
                        continue;
                    }
                }
                yield return best;
            }
        }
        foreach (var tier in offers.GroupBy(b => b.Goal.Directed).OrderByDescending(g => g.Key))
        {
            foreach (var bid in tier.OrderByDescending(b => b.UpperBound).ThenBy(b => b.Goal.Place.Id))
            {
                foreach (var op in Finalists(bid.UpperBound)) yield return op;
                if (handled.Contains(bid.Goal.Place.Id)) continue;
                foreach (var op in Options(bid, group, handled, reserves)) Offer(op);
            }
            foreach (var op in Finalists(long.MinValue)) yield return op;
        }
    }

    private IEnumerable<Operation> Options(Bid bid, AiGroup group, HashSet<int> handled, Reserves reserves)
    {
        var goal = bid.Goal;
        Assault? direct = null;
        long value = 0;
        foreach (var (plan, score) in Approaches(bid, group, handled, reserves))
        {
            if (plan.Target.Id == goal.Place.Id)
            {
                direct = plan;
                value = score;
            }
            else if (!Held(plan, score))
                yield return new(goal, plan.Target, score, plan);
        }

        if (forward.Best(goal, bid.Stops, reserves, direct, group) is { } staged)
        {
            // The direct survey uses a basic formation. Price a slow siege column
            // on the same basis as the staged march before comparing other goals.
            long score = goal.AfterDays(staged.Days, staged.Soldiers);
            if (direct is not null && forward.LocalAttack(direct, staged, assaults) is { } local)
            {
                direct = local;
                value = Score(bid, local, reserves);
            }
            else if (direct is not null && staged.DirectDays is int days)
                value = Math.Min(value, Score(bid, direct, reserves, days));
            if (!reserves.Musters.Holds(staged.Stop.Id, goal, goal.Place.Id, score) &&
                !staged.Partners.Any(id => reserves.Musters.Holds(id, goal, goal.Place.Id, score)) &&
                !staged.Columns.Any(c => reserves.Musters.Holds(c.Source.Origin.Place.Id, goal, goal.Place.Id, score)))
                yield return new(goal, goal.Place, score, null, staged);
        }
        if (direct is not null && !Held(direct, value))
            yield return new(goal, goal.Place, value, direct);

        bool Held(Assault attack, long score) => attack.Columns.Count == 0
            ? reserves.Musters.Holds(attack.Lead.Place.Id, goal, attack.Target.Id, score)
            : attack.Columns.Any(c => reserves.Musters.Holds(c.Source.Origin.Place.Id, goal, attack.Target.Id, score));
    }

    private IEnumerable<(Assault Plan, long Value)> Approaches(Bid bid, AiGroup group,
        HashSet<int> handled, Reserves reserves)
    {
        var goal = bid.Goal;
        var objective = goal.Place;
        // A post which cannot reach a distant pass may be the best source for
        // its covering city. Reapply reserves against the actual first objective.
        AttackOrigin[] ForStep(SettlementState site) => reserves.For(site, goal)
            .Where(o => forces.CanStage(o.Place, site, false)).ToArray();
        Assault? Opening(SettlementState site)
        {
            var nearby = ForStep(site);
            if (nearby.Length == 0 || !estimates.MayAdvance(site, nearby, false, group)) return null;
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
                yield return (bypass, Score(bid, bypass, reserves));
            }
            var available = direct ? bid.Origins : ForStep(step);
            var actualLead = direct ? lead : reserves.For(step, goal).FirstOrDefault(o => o.Place.Id == lead.Place.Id);
            if (actualLead is null)
            {
                // A different approach cannot reuse the original city's construction sites.
                actualLead = available.FirstOrDefault();
                if (actualLead is null) continue;
                regions = [];
            }
            var plan = assaults.Review(step, available, actualLead, regions, group, direct && goal.Directed);
            if (plan is not null)
            {
                var main = plan.Columns.Count > 0 ? plan.Columns[0].Source : null;
                long score = Score(bid, plan, reserves);
                if (direct && step.Kind == SettlementKind.Facility && plan.Need.Support.Total == 0 &&
                    main?.Risk?.Strongest is { Guard: > 0 } exposure &&
                    exposure.Battery.Site is { Kind: SettlementKind.City } cover && cover.OwnerId == step.OwnerId &&
                    cover.Soldiers <= step.Soldiers && !handled.Contains(cover.Id) && inspected.Add(cover.Id) && forces.Target(cover) &&
                    Opening(cover) is { } opening)
                {
                    yield return (opening, Score(bid, opening, reserves));
                    score -= exposure.Guard;
                }
                yield return (plan, score);
            }
            if (direct && plan?.Sources.Count == bid.Origins.Length) yield break;
        }
    }

    private long Score(Bid bid, Assault plan, Reserves reserves, int? arrival = null)
    {
        if (plan.Build is { } build)
            return Math.Min(bid.UpperBound, bid.Goal.AfterDays(build.Days,
                build.Command.Soldiers) - build.Cost);
        return Math.Min(bid.UpperBound, Price(bid.Goal, plan, reserves, arrival));
    }

    private long Price(Objective goal, Assault plan, Reserves reserves, int? arrival, long omitted = 0)
    {
        var (troops, contact, loss, opposition) = plan.ApproachCost();
        long score = goal.AfterDays(arrival ?? contact, troops) - loss - opposition / 2 - omitted;
        if (plan.Target.Id != goal.Place.Id) score -= plan.Target.Soldiers / 2;
        if (reserves.Situation.Goals.Count > 1) score -= estimates.HoldingShortfall(plan, reserves, Math.Max(0, troops - omitted - loss));
        return score;
    }

    private void RecordOrders(Operation operation, long before, CampaignTurn turn, CampaignScheduler.Proposal? sent)
    {
        var goal = operation.Goal.Place;
        var step = operation.Target;
        UnitState? main = null, screen = null;
        int arrivingTeams = 0;
        long arrivingTroops = 0;
        foreach (var unit in forces.World.Units)
        {
            if (unit.Id < before || !forces.Direct(unit) || unit.ServicePlaceId is not int home) continue;
            turn.Occupied.Add(home);
            if (operation.Staging is { } forwardPlan && ReturningTo(unit, forwardPlan.Stop.Id))
            {
                arrivingTeams++;
                arrivingTroops += unit.Soldiers;
            }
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
        CampaignPreparation? preparation = null;
        if (staging)
        {
            var post = forces.GetSettlement(homeId)!;
            uint demand = (uint)Math.Min(post.SoldierCapacity, post.Soldiers + arrivingTroops);
            preparation = CampaignPreparation.Require(post, forces.People(homeId).Length, demand, arrivingTeams + 1, 0, null);
        }
        var campaign = new Campaign(forces.Owner, forces.CorpsId, goal.Id, goal.OwnerId, step.Id, homeId, phase,
            preparation, forces.World.Clock.DayNumber);
        if (sent is { Pending.IsEmpty: false })
            campaign = campaign.WithDepartures(sent.Pending, forces.World, before) with { Reserves = sent.Reserves };
        turn.Orders.Add(campaign);
    }
}
