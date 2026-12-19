using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;
using static San9.Application.AI.Military.Offense.WavePlanner;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignScheduler(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, AssaultEstimate estimates, FormationPlanner formations, MarchApproach approaches,
    WavePlanner waves)
{
    // One risk calculation for comparing windows and checking the actually prepared orders.
    private long Delivered(List<Column> plans, AssaultPolicy policy, Sortie? screen = null)
    {
        long credit = 0;
        WaveExposure? exposure = null;
        foreach (var column in plans)
        {
            credit += column.Credit;
            if (column.Risk is null) continue;
            (exposure ??= new()).Add(column.Risk, column.Delay, column.Credit);
        }
        if (exposure is null) return credit;
        return exposure.EffectiveCredit(credit, policy, Cover);

        long Cover(int site, long deadline) => approaches.ApproachingCover(site, deadline) +
            (screen?.Command.Order.SettlementId == site && screen.Route.Days <= deadline ? screen.Command.Soldiers : 0);
    }

    // Each departure changes the garrison left for the next one. The public
    // rules round each post and each unit separately.
    private CampaignCost Include(CampaignCost cost, Sortie sortie, List<Column> prior)
    {
        var command = sortie.Command;
        var home = forces.GetSettlement(command.SettlementId)!;
        uint remaining = home.Soldiers;
        foreach (var column in prior)
            if (column.Command.SettlementId == home.Id) remaining -= column.Command.Soldiers;
        long daily = FoodSupplyForecast.DeploymentExpenditure(remaining, command.Soldiers, 1, home.Wounded, home.ConsumesFood);
        return cost.Together(new(formations.Cost(command), daily, sortie.Route.Days + ReinforcementWindow));
    }

    // Try the whole wave first. A shorter approach may still fit the food budget.
    private (List<Column> Columns, CampaignCost Cost) SelectWave(List<Column> options, Assault assault)
    {
        var account = forces.Force.IsBarbarian ? null : forces.Economy.Budget();
        List<Column>? best = null;
        long value = -1;
        CampaignCost selected = default;
        foreach (int end in options.Select(p => p.Days).Distinct().OrderDescending())
        {
            var plans = new List<Column>(options.Count);
            var cost = new CampaignCost(0, 0, end + ReinforcementWindow, 0);
            foreach (var column in options)
            {
                if (column.Days > end) continue;
                var timing = column.Sortie.Occupation ? default : assault.Timing;
                if (timing.Miss(column.Days, end) > 0) continue;
                var next = Include(cost, column.Sortie, plans);
                if (account is not null)
                {
                    if (!next.Covered(account)) continue;
                    if (plans.Count > 0 && !next.Covered(account, 2) &&
                        Delivered(plans, assault.Policy) >= assault.Need.Minimum) continue;
                }
                int wait = timing.Wait(column.Days, end);
                plans.Add(wait == 0 ? column : Schedule(column.Sortie, column.Credit, wait));
                cost = next;
            }
            if (!plans.Any(p => p.Days == end)) continue;
            if (plans.Count == options.Count && plans.All(p => p.Risk is null)) return (plans, cost);
            long credit = Delivered(plans, assault.Policy);
            if (credit < value) continue;
            best = plans;
            value = credit;
            selected = cost;
        }
        return (best ?? [], selected);
    }

    private Column Schedule(Sortie sortie, long credit, int wait)
    {
        var command = sortie.Command;
        if (wait is > 0 and <= MaxDepartureDelay)
            sortie = sortie with { Command = command with { DepartureDelayDays = wait } };
        var home = forces.GetSettlement(command.SettlementId)!;
        var risk = risks.AssessMarch(home.Morale, command.Order.SettlementId!.Value, sortie.Route, command.FormationId,
            command.NavalFormationId, command.Soldiers, command.OfficerIds.Max(id => forces.Abilities[id].Leadership), departureDelay: wait);
        return new(sortie, credit, risk, wait);
    }

    // Validate the current orders first. Future departures reserve troops and
    // officers in the preview but never enter the simulation until their turn.
    private List<PreparedDeployment>? Prepare(List<Column> plans, Sortie? cover)
    {
        var batch = orders.PrepareDeployments();
        var ready = new List<PreparedDeployment>(plans.Count + 1);
        if (cover is not null)
        {
            if (batch.TryPrepare(cover.Command, out var screen) != CommandRejection.None) return null;
            ready.Add(screen!);
        }
        foreach (var column in plans)
        {
            if (column.Deferred) continue;
            if (batch.TryPrepare(column.Command, out var order) != CommandRejection.None) return null;
            ready.Add(order!);
        }
        foreach (var column in plans)
            if (column.Deferred && batch.TryPrepare(column.Command, out _) != CommandRejection.None)
                return null;
        return ready;
    }

    internal bool Send(List<PreparedDeployment> ready)
    {
        if (ready.Count > orders.Remaining) return false;
        foreach (var deployment in ready)
        {
            if (!orders.More) return false;
            long sequence = forces.World.Simulation.NextSequence;
            var command = deployment.Command with { CommandId = SimulationIdentity.Command(sequence, forces.Owner), Sequence = sequence };
            if (!orders.Send(command, deployment)) return false;
        }
        return true;
    }

    private ImmutableArray<CampaignDeparture> Pending(List<Column> plans)
    {
        return [.. plans.Where(p => p.Deferred).Select(p => new CampaignDeparture(
            p.Command.SettlementId, p.Command.Soldiers, p.Command.OfficerIds,
            forces.World.Clock.DayNumber + p.Delay, p.Days, p.Command.Waypoint))];
    }

    // Only a still-marching army can call up its partners. Loss of a base,
    // a threatened reserve or a missed rendezvous returns the plan for review.
    internal ImmutableArray<CampaignDeparture> Resume(Campaign campaign, Situation situation, AiGroup group)
    {
        if (forces.GetSettlement(campaign.TargetId) is not { } target || !forces.Target(target) ||
            target.OwnerId != campaign.OpponentId || orders.AbandonedTargets.Contains(target.Id)) return [];
        long today = forces.World.Clock.DayNumber;
        int arrival = int.MaxValue, deadline = int.MaxValue;
        foreach (var unit in forces.World.Units)
        {
            if (!campaign.RallyUnitIds.Contains(unit.Id) || !forces.Direct(unit) || !CanContribute(unit) || unit.HasForcedReturn ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } attack ||
                attack.SettlementId != target.Id || navigation.OrderDays(unit, attack) is not int days) continue;
            int until = estimates.SupportUntil(target, unit, days);
            if (until < days) continue;
            arrival = Math.Min(arrival, days);
            deadline = Math.Min(deadline, until);
        }
        if (arrival == int.MaxValue) return [];
        var policy = estimates.PolicyFor(target, group);
        var need = estimates.Assess(target, policy, arrival);
        var plans = new List<Column>(campaign.Pending.Length);
        var cost = new CampaignCost(0, 0, arrival + ReinforcementWindow, 0);
        var wave = new AssaultWave(need.Support.Mix, new(int.MaxValue, deadline), need.Defense - target.Soldiers);
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        foreach (var part in campaign.Pending)
        {
            if (!situation.Posts.TryGetValue(part.HomeId, out var post) || post.Threat > 0 ||
                post.Place.Morale < AttackMorale || !forces.CanStartSettlementWork(part.HomeId) ||
                post.Place.Soldiers - post.Hold(target.Id) < part.Soldiers +
                    plans.Where(c => c.Command.SettlementId == part.HomeId).Sum(c => (long)c.Command.Soldiers))
                return [];
            var people = forces.CommandersAt(part.HomeId).Where(p => part.OfficerIds.Contains(p.Id)).ToArray();
            if (people.Length != part.OfficerIds.Length || post.ThreatId != target.Id &&
                post.CommanderId is int guard && part.OfficerIds.Contains(guard)) return [];
            var sortie = formations.PlanSortie(post.Place, people, part.Soldiers, order, target, null, false, false, 0,
                forces.OffensiveFunds - cost.Funds, wave, part.Waypoint);
            if (sortie is null || sortie.Command.Soldiers != part.Soldiers) return [];
            int days = sortie.Route.Days;
            int wait = wave.Timing.Wait(days, arrival);
            // A stalled lead may not keep the base reserved past the planned
            // contact day. A late partner can still join a surviving lead.
            if (wave.Miss(days) > 0 || wait > MaxDepartureDelay && today >= part.DepartureDay + part.MarchDays)
                return [];
            cost = Include(cost, sortie, plans);
            var credit = approaches.MarchCredit(post.Place, target, part.Soldiers, days, false);
            plans.Add(Schedule(sortie, credit, wait));
            wave = wave.Add(sortie, forces.IsSiege(sortie.Command.FormationId) && !sortie.Route.EndsOnWater);
        }
        int contact = plans.Max(p => p.Arrival);
        if (contact != arrival) need = estimates.Assess(target, policy, contact);
        long strength = plans.Sum(p => (long)p.Command.Soldiers) + RemainingReserve(campaign, situation, plans);
        if (!cost.Covered(forces.Economy.Budget()) ||
            !need.Satisfied(strength, Delivered(plans, policy), contact, false)) return [];
        var ready = Prepare(plans, null);
        if (ready is null || !Send(ready)) return [];
        // Keep the original contact day as the limit on further postponements.
        return [.. campaign.Pending.Where((_, index) => plans[index].Deferred)];
    }

    private long RemainingReserve(Campaign campaign, Situation situation, List<Column> plans)
    {
        long strength = 0;
        foreach (var reserve in campaign.Reserves)
        {
            if (!situation.Posts.TryGetValue(reserve.HomeId, out var post) || post.Threat > 0 ||
                post.Place.Morale < AttackMorale || post.CommanderId == reserve.CommanderId && post.ThreatId != campaign.TargetId ||
                !forces.CommandersAt(reserve.HomeId).Any(o => o.Id == reserve.CommanderId && forces.Capacity(o) >= reserve.Soldiers))
                continue;
            long free = post.Place.Soldiers - post.Hold(campaign.TargetId) -
                plans.Where(c => c.Command.SettlementId == reserve.HomeId).Sum(c => (long)c.Command.Soldiers);
            if (free >= campaign.Reserves.Where(r => r.HomeId == reserve.HomeId).Sum(r => (long)r.Soldiers))
                strength += reserve.Soldiers;
        }
        return strength;
    }

    // Reserve command capacity before selecting companions. A failed or
    // unaffordable allocation cannot be recycled as campaign depth.
    private ImmutableArray<CampaignReserve> ReservesFor(Assault assault, long missing,
        List<Column>? plans = null, Sortie? cover = null)
    {
        if (missing <= 0) return [];
        var reserves = ImmutableArray.CreateBuilder<CampaignReserve>();
        foreach (var source in assault.Sources)
        {
            var origin = source.Origin;
            if (origin.Place.Id == cover?.Command.SettlementId) continue;
            long spare = origin.Available;
            int assigned = 0;
            foreach (var column in assault.Columns)
            {
                if (column.Source != source) continue;
                spare -= column.Soldiers;
                assigned++;
            }
            if (spare <= 0) continue;
            var officers = origin.Officers;
            if (plans is not null)
            {
                officers = officers.Where(o => !plans.Any(c => c.Command.OfficerIds.Contains(o.Id))).ToArray();
                assigned = 0;
            }
            uint limit = forces.FormationCapacity(origin.Formations);
            for (int i = assigned; i < officers.Length - 1 && spare > 0; i++)
            {
                var officer = officers[i];
                uint capacity = Math.Min(limit, forces.Capacity(officer));
                if (capacity < MinimumAttack(origin.Place)) break;
                uint amount = (uint)Math.Min(Math.Min(spare, capacity), missing);
                reserves.Add(new(origin.Place.Id, amount, officer.Id));
                spare -= amount;
                missing -= amount;
                if (missing == 0) return reserves.ToImmutable();
            }
        }
        return reserves.ToImmutable();
    }

    internal sealed record Proposal(List<PreparedDeployment> Ready, ImmutableArray<CampaignDeparture> Pending,
        ImmutableArray<CampaignReserve> Reserves, int Contact, long Omitted);

    internal Proposal? Review(Assault assault, Reserves? reserves)
    {
        var target = assault.Target;
        var support = assault.Need.Support;
        bool reinforcing = support.Total > 0;
        var wave = new AssaultWave(support.Mix, assault.Timing, assault.ExpectedRelief,
            Detachment: assault.Columns is [var single] &&
                estimates.CanDetach(target, single, assault.Need, assault.ExpectedRelief));
        long allocated = assault.Columns.Sum(c => (long)c.Soldiers);
        var reserve = ReservesFor(assault, assault.Need.Advantage - allocated);
        var options = waves.FormColumns(assault, wave, forces.OffensiveFunds, reserve);
        if (options.Count == 0) { orders.Send(null); return null; }
        var (plans, cost) = SelectWave(options, assault);
        if (plans.Count == 0) return null;

        Sortie? cover = null;
        if (!reinforcing && reserves is { Origins.Count: > 1 } && plans.Count < orders.Remaining)
        {
            cover = waves.PinningAttack(target, reserves, plans, forces.OffensiveFunds - cost.Funds);
            if (cover is not null && !Include(cost, cover, plans).Covered(forces.Economy.Budget())) cover = null;
        }
        var prepared = Prepare(plans, cover);
        if (prepared is null) { orders.Send(null); return null; }
        long total = Delivered(plans, assault.Policy, cover);
        var first = plans.MinBy(p => p.Arrival)!;
        int arrival = first.Arrival;
        var actual = estimates.Assess(target, assault.Policy, arrival, opening: true, first.Risk);
        long committed = plans.Sum(p => (long)p.Command.Soldiers);
        long omitted = allocated - committed;
        bool deferred = plans.Any(p => p.Deferred);
        if (omitted != 0 || actual.Advantage != assault.Need.Advantage || cover is not null)
            reserve = ReservesFor(assault, actual.Advantage - committed, plans, cover);
        if (!actual.Satisfied(committed + reserve.Sum(r => (long)r.Soldiers), total, arrival, assault.Directed)) return null;
        if (prepared.Count == 0 || prepared.Count > orders.Remaining) return null;
        return new(prepared, deferred ? Pending(plans) : [], reserve, arrival, omitted);
    }
}
