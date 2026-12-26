using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Strategy;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    AssaultEstimate estimates, MarchApproach approaches, FrontPlanner fronts, MusterPlanner muster, ForwardPlanner forward,
    AttackSources sources, AssaultPlanner assaults, CampaignScheduler scheduler, AttackRequestPlanner requests, AiRandom random)
{
    private AttackOrigin[] Origins() => forces.WorkSources.Select(s => sources.ForCampaign(s)).OfType<AttackOrigin>().ToArray();

    private SettlementState[] BarbarianObjectives(AttackOrigin[] local, OffensiveStrategy strategy)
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

    internal void Attack(OffensiveStrategy strategy, bool continuationOnly)
    {
        if (!forces.Force.IsBarbarian || !orders.AttackAllowed)
        {
            PlanCampaigns(strategy, continuationOnly);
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
                if (!assaults.MayAdvance(objective, origins, directed)) continue;
                // A blocked first approach need not suppress a nearby harbor's independent route.
                foreach (var origin in local.Where(o => forces.CanStage(o.Place, objective, directed))
                    .OrderByDescending(o => o.Potential).ThenBy(o => navigation.TravelEstimate(o.Place, objective, o.Formations)).Take(2))
                {
                    var target = approaches.AttackTargetAlongRoute(origin, objective);
                    if (target is null || !evaluated.Add(target.Id)) continue;
                    issued = assaults.Review(target, origins, target.Id == strategy.TargetSettlementId)
                        is { } plan &&
                        scheduler.Review(plan, null) is { } proposal && orders.SendBatch(proposal.Ready).Count > 0;
                    if (issued || !orders.More || target.Id == objective.Id) break;
                }
                if (issued) break;
            }
            if (!ReferenceEquals(before, forces.World) && orders.More) origins = Origins();
        }
    }

    private sealed record Bid(Objective Goal, AttackOrigin[] Origins, Post[] Stops, long UpperBound);

    private sealed record Operation(Objective Goal, long Value, Assault? Attack,
        ForwardPlan? Staging = null, CampaignScheduler.Proposal? Proposal = null)
    {
        internal SettlementState Target => Attack?.Target ?? Goal.Place;
    }

    private void ReviewCampaigns(CampaignTurn turn, Situation situation)
    {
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
    }

    // Do not open routes for unrelated objectives on a continuation-only turn.
    private IEnumerable<Campaign> Resume(CampaignTurn turn)
    {
        foreach (var prior in orders.Campaigns)
        {
            if (prior.Pending.IsEmpty) { yield return prior; continue; }
            var posts = fronts.Posts();
            if (!posts.ContainsKey(prior.BaseId) || prior.FollowOrders(forces.World, forces.Corps) is not { } active)
                continue;
            var proposal = scheduler.Resume(active, posts, out bool attempted);
            var accepted = proposal is null ? [] : orders.SendBatch(proposal.Ready, fromPending: true);
            if (attempted) turn.Attempted.Add(prior.TargetId);
            turn.Handled.Add(prior.ObjectiveId);
            turn.Handled.Add(prior.TargetId);
            yield return turn.Record(active, proposal, accepted);
        }
    }

    private void PlanCampaigns(OffensiveStrategy strategy, bool continuationOnly)
    {
        if (!orders.More || forces.Corps.Delegation is DomesticDelegation) return;
        var turn = new CampaignTurn();
        turn.Handled.UnionWith(orders.AbandonedTargets);
        if (orders.AttackAllowed && orders.Campaigns.Any(c => !c.Pending.IsEmpty))
            orders.Campaigns = [.. Resume(turn)];
        turn.Request = orders.CanFulfill ? requests.Review() : null;
        if (!orders.AttackAllowed || continuationOnly || !orders.More)
        {
            IssueRequest(turn, null);
            return;
        }
        var situation = fronts.Survey(strategy);
        ReviewCampaigns(turn, situation);
        while (true)
        {
            var origins = ReadyBases(turn.Occupied);
            var assemblies = muster.PlanAssemblies(situation, turn, origins);
            var reserves = new Reserves(situation, origins, assemblies);
            if (!IssueNext(reserves, turn))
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

    private bool IssueNext(Reserves reserves, CampaignTurn turn)
    {
        if (!orders.More || reserves.Origins.Count == 0)
            return IssueRequest(turn, reserves.Musters);
        var offers = new List<Bid>();
        foreach (var goal in reserves.Situation.Goals)
        {
            if (turn.Handled.Contains(goal.Place.Id) || !goal.Worthwhile(goal.Value)) continue;
            var origins = goal.Bases.Where(b => !reserves.Musters.Holds(b.Place.Id, goal, goal.Place.Id))
                .Select(b => reserves.Origins.TryGetValue(b.Place.Id, out var origin) ? origin.Against(b, goal.Place.Id) : null)
                .OfType<AttackOrigin>().ToArray();
            if (origins.Length > 0 && !assaults.MayAdvance(goal.Place, origins, goal.Directed)) origins = [];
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
        if (turn.Request is { } request)
        {
            // A campaign that can stand on its own uses the attack quota. Only
            // an unmet promise can claim a source ahead of discretionary fronts.
            bool Priority(Bid bid) => bid.Goal.Directed || bid.Goal.Place.Id == request.Target.Id;
            if (IssueCampaign(offers.Where(Priority), turn, reserves) || IssueRequest(turn, reserves.Musters)) return true;
            offers.RemoveAll(Priority);
        }
        return IssueCampaign(offers, turn, reserves);
    }

    private bool IssueRequest(CampaignTurn turn, Assemblies? assemblies)
    {
        if (turn.Request is not { } goal) return false;
        // Review a gap once per corps. Later independent attacks cannot reopen
        // the same bid or turn a refused campaign into a diplomatic order.
        turn.Request = null;
        int target = goal.Target.Id;
        if (orders.AbandonedTargets.Contains(target))
        {
            goal.Trace?.Assessment = RequestAssessment.Withdrawing;
            return false;
        }
        if (turn.Attempted.Contains(target))
        {
            goal.Trace?.Assessment = RequestAssessment.CampaignAttempted;
            return false;
        }
        if (orders.RequestAllocation?.Request != goal.Request) orders.RequestAllocation = new(goal.Request);
        var allocation = orders.RequestAllocation;
        if (allocation.Closed || !orders.CanFulfill)
        {
            goal.Trace?.Assessment = RequestAssessment.LimitReached;
            return false;
        }
        foreach (var offer in requests.Proposals(goal, allocation, turn, assemblies))
        {
            bool accepted = orders.SendRequest(offer.Command, out bool prepared);
            orders.RequestAllocation = allocation = allocation.After(offer.Home, accepted);
            if (offer.Command is not null)
                offer.Trace?.Assessment = accepted ? AttackAssessment.Accepted :
                    prepared ? AttackAssessment.Rejected : AttackAssessment.PreparationFailed;
            if (accepted)
            {
                goal.Trace?.Assessment = RequestAssessment.Dispatched;
                turn.Handled.Add(target);
                turn.Occupied.Add(offer.Home);
                return true;
            }
            if (allocation.Closed || !orders.CanFulfill) break;
        }
        return false;
    }

    private bool IssueCampaign(IEnumerable<Bid> offers, CampaignTurn turn, Reserves reserves)
    {
        foreach (var operation in Compare(offers, turn, reserves))
        {
            if (!orders.More) break;
            if (turn.Handled.Contains(operation.Target.Id) || turn.Handled.Contains(operation.Goal.Place.Id)) continue;
            // An unsuccessful forward preview still allows a direct attack.
            if (operation.Staging is null)
            {
                turn.Handled.Add(operation.Target.Id);
                turn.Attempted.Add(operation.Target.Id);
            }
            var ready = operation.Staging is { } stage ? forward.Prepare(stage) : operation.Proposal?.Ready;
            if (ready is null) continue;
            // A pinning column has its own actual target, possibly the promised site.
            foreach (var part in ready)
                if (part.Command.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int step })
                    turn.Attempted.Add(step);
            // Only a selected, executable assault can be deferred. The target is already handled this round.
            var trial = operation.Proposal is null ? null : forces.Trial?.Select(forces, operation.Goal.Place.Id, operation.Target.Id, ready);
            if (trial is { Defer: true }) continue;
            var accepted = orders.SendBatch(ready);
            trial?.Accepted = accepted.Count;
            if (accepted.Count == 0) continue;
            turn.Handled.Add(operation.Target.Id);
            turn.Handled.Add(operation.Goal.Place.Id);
            RecordOrders(operation, accepted, turn);
            return true;
        }
        return false;
    }

    // A cheap upper bound lets us stop opening routes as soon as no unseen objective
    // can improve the best executable proposal.
    private IEnumerable<Operation> Compare(IEnumerable<Bid> offers, CampaignTurn turn, Reserves reserves)
    {
        var handled = turn.Handled;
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
                if (best.Attack is { } attack && best.Proposal is null)
                {
                    int before = orders.Remaining;
                    if (scheduler.Review(attack, reserves) is not { } proposal)
                    {
                        if (orders.Remaining < before) turn.Attempted.Add(attack.Target.Id);
                        continue;
                    }
                    long price = Price(best.Goal, attack, reserves, proposal: proposal);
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
                foreach (var op in Options(bid, handled, reserves)) Offer(op);
            }
            foreach (var op in Finalists(long.MinValue)) yield return op;
        }
    }

    private IEnumerable<Operation> Options(Bid bid, HashSet<int> handled, Reserves reserves)
    {
        var goal = bid.Goal;
        Assault? direct = null;
        long value = 0;
        foreach (var (plan, score) in Approaches(bid, handled, reserves))
        {
            if (plan.Target.Id == goal.Place.Id)
            {
                direct = plan;
                value = score;
            }
            else if (!Held(plan, score))
                yield return new(goal, score, plan);
        }

        if (forward.Best(goal, bid.Stops, reserves, direct) is { } staged)
        {
            // The direct survey uses a basic formation. Price a slow siege column
            // on the same basis as the staged march before comparing other goals.
            long score = goal.AfterDays(staged.Days, staged.Soldiers);
            if (direct is not null && forward.LocalAttack(direct, staged) is { } local)
            {
                direct = local;
                value = Score(bid, local, reserves);
            }
            else if (direct is not null && staged.DirectDays is int days)
                value = Math.Min(value, Score(bid, direct, reserves, days));
            if (!reserves.Musters.Holds(staged.Stop.Id, goal, goal.Place.Id, score) &&
                !staged.Partners.Any(id => reserves.Musters.Holds(id, goal, goal.Place.Id, score)) &&
                !staged.Columns.Any(c => reserves.Musters.Holds(c.Source.Origin.Place.Id, goal, goal.Place.Id, score)))
                yield return new(goal, score, null, staged);
        }
        if (direct is not null && !Held(direct, value))
            yield return new(goal, value, direct);

        bool Held(Assault attack, long score) =>
            attack.Columns.Any(c => reserves.Musters.Holds(c.Source.Origin.Place.Id, goal, attack.Target.Id, score));
    }

    private IEnumerable<(Assault Plan, long Value)> Approaches(Bid bid,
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
            if (nearby.Length == 0 || !assaults.MayAdvance(site, nearby, false)) return null;
            foreach (var origin in nearby.OrderBy(o => navigation.TravelEstimate(o.Place, site, o.Formations)))
            {
                if (approaches.AttackTargetAlongRoute(origin, site)?.Id != site.Id) continue;
                return assaults.Review(site, nearby, false);
            }
            return null;
        }

        var inspected = new HashSet<int>();
        foreach (var lead in bid.Origins.OrderByDescending(o => o.Potential)
            .ThenBy(o => navigation.TravelEstimate(o.Place, objective, o.Formations)).ThenBy(o => o.Place.Id))
        {
            var step = approaches.AttackTargetAlongRoute(lead, objective);
            if (step is null || handled.Contains(step.Id) || !inspected.Add(step.Id) || !forces.Target(step)) continue;
            bool direct = step.Id == objective.Id;
            if (!direct && MusterPlanner.MayBypass(step, objective) &&
                !inspected.Contains(objective.Id) &&
                assaults.Review(objective, bid.Origins, goal.Directed, lead, step) is { } bypass)
            {
                inspected.Add(objective.Id);
                yield return (bypass, Score(bid, bypass, reserves));
            }
            var available = direct ? bid.Origins : ForStep(step);
            if (available.Length == 0) continue;
            var plan = assaults.Review(step, available, direct && goal.Directed);
            if (plan is not null)
            {
                var main = plan.Columns[0].Source;
                long score = Score(bid, plan, reserves);
                if (direct && step.Kind == SettlementKind.Facility && plan.Need.Support.Total == 0 &&
                    main.Risk?.Strongest is { Guard: > 0 } exposure &&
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
        return Math.Min(bid.UpperBound, Price(bid.Goal, plan, reserves, arrival));
    }

    private long Price(Objective goal, Assault plan, Reserves reserves, int? arrival = null,
        CampaignScheduler.Proposal? proposal = null)
    {
        var forecast = proposal?.Forecast ?? plan.Forecast;
        long omitted = plan.Forecast.Soldiers - forecast.Soldiers;
        long score = goal.AfterDays(arrival ?? forecast.Contact, forecast.Soldiers) -
            forecast.Loss - forecast.Opposition / 2 - omitted;
        if (plan.Target.Id != goal.Place.Id) score -= plan.Target.Soldiers / 2;
        if (reserves.Situation.Goals.Count > 1)
            score -= HoldingShortfall(plan.Target, proposal?.Need ?? plan.Need, reserves,
                Math.Max(0, forecast.Soldiers - forecast.Loss), Used);
        return score;

        bool Used(int home) => proposal?.Uses(home) ?? plan.Columns.Any(c => c.Source.Origin.Place.Id == home);
    }

    // Compare the first local counterattack with the troops likely to remain on site.
    // This is a ranking cost, never a veto. Do not spend a second time the officers
    // or soldiers already committed to the opening wave or to a different defense.
    private long HoldingShortfall(SettlementState site, AssaultNeed need, Reserves reserves, long delivered,
        Func<int, bool> used)
    {
        if (!site.CanHostPersons || forces.March is not { } march ||
            !forces.CanSelect(forces.Force, march)) return 0;
        var travel = forces.Rules.Travel(march.Land, march.Naval, ConvoySize);
        var destination = forces.Rules.SettlementArea(site);
        long holding = Math.Max(0, need.Support.Own + delivered - need.Defense / 2);
        var (threat, deadline) = estimates.HoldingThreat(site, holding);
        if (threat == holding) return 0;
        long gap = threat - holding;
        long best = 0;
        foreach (var origin in reserves.Origins.Values)
        {
            int id = origin.Place.Id;
            if (reserves.Musters.Used.Contains(id) || used(id) ||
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

    private void RecordOrders(Operation operation, IReadOnlyList<UnitState> accepted, CampaignTurn turn)
    {
        var goal = operation.Goal.Place;
        var step = operation.Target;
        int homeId;
        CampaignPreparation? preparation = null;
        if (operation.Staging is { } stage)
        {
            var stop = stage.Stop;
            homeId = stop.Id;
            turn.Occupied.Add(homeId);
            if (accepted.Count == stage.Columns.Count) turn.Occupied.UnionWith(stage.Partners);
            long arrivals = accepted.Sum(u => (long)u.Soldiers);
            uint demand = (uint)Math.Min(stop.SoldierCapacity, stop.Soldiers + arrivals);
            preparation = CampaignPreparation.Require(stop, forces.People(homeId).Length, demand,
                accepted.Count + stage.LocalTeams + 1, 0, null);
        }
        else
        {
            // A covering attack becomes the current step only if all main columns failed.
            UnitState? main = null;
            foreach (var unit in accepted)
            {
                if (unit.Order?.SettlementId is int screen && screen != step.Id) turn.Handled.Add(screen);
                else if (main is null || unit.Soldiers > main.Soldiers) main = unit;
            }
            if (main is null)
            {
                main = accepted[0];
                step = forces.GetSettlement(main.Order!.SettlementId!.Value)!;
            }
            homeId = main.ServicePlaceId!.Value;
        }
        if (goal.OwnerId != step.OwnerId) goal = step;
        var phase = preparation is null ? CampaignPhase.Advancing : CampaignPhase.Gathering;
        var campaign = new Campaign(forces.Owner, forces.CorpsId, goal.Id, goal.OwnerId, step.Id, homeId, phase,
            preparation, forces.World.Clock.DayNumber);
        turn.Orders.Add(turn.Record(campaign, operation.Proposal, accepted));
    }
}
