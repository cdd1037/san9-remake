using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class CampaignScheduler(CorpsForces forces, MilitaryOrders orders,
    MarchRiskEvaluator risks, AssaultEstimate estimates, FormationPlanner formations, MarchApproach approaches,
    WavePlanner waves, OffensiveStrategy strategy, AssaultPlanner assaults)
{
    private sealed class Window(int end)
    {
        internal readonly List<AssaultColumn> Columns = [];
        internal readonly DepartureBudget Budget = new(end + ReinforcementWindow);
        internal readonly WaveForecast Forecast = new();

        internal void Add(SettlementState home, AssaultColumn column, CampaignCost cost)
        {
            Columns.Add(column);
            Budget.Add(home, column.Command.Soldiers, column.Command.OfficerIds.Length, cost);
            // The escort faces threats earlier, but the full assault is only available at the rendezvous.
            Forecast.Add(column.Command.Soldiers, column.RallyDay, column.Delay, column.Risk, column.Credit);
        }
    }

    private long Delivered(Window window, AssaultPolicy policy, Sortie? screen = null) =>
        window.Forecast.Delivered(policy, (site, deadline) => approaches.ApproachingCover(site, deadline) +
            (screen?.Command.Order.SettlementId == site && screen.Route.Days <= deadline ? screen.Command.Soldiers : 0));

    private CampaignCost Include(Window window, SettlementState home, Sortie sortie) =>
        window.Budget.Including(home, sortie.Command.Soldiers, formations.Cost(sortie.Command),
            sortie.Route.Days + ReinforcementWindow);

    // Try the whole wave first. A shorter approach may still fit the food budget.
    private Window? SelectWave(List<AssaultColumn> options, Assault assault)
    {
        var account = forces.Force.IsBarbarian ? null : forces.Economy.Budget();
        Window? best = null;
        long value = -1;
        foreach (int end in options.Select(p => p.Days).Distinct().OrderDescending())
        {
            var window = new Window(end);
            var plans = window.Columns;
            foreach (var column in options)
            {
                if (column.Days > end) continue;
                var timing = column.Sortie.Occupation ? default : assault.Timing;
                if (timing.Miss(column.Days, end) > 0) continue;
                var home = forces.GetSettlement(column.Command.SettlementId)!;
                var next = Include(window, home, column.Sortie);
                if (account is not null)
                {
                    if (!next.Covered(account)) continue;
                    if (plans.Count > 0 && !next.Covered(account, 2) &&
                        Delivered(window, assault.Policy) >= assault.Need.Minimum) continue;
                }
                int wait = timing.Wait(column.Days, end);
                window.Add(home, wait == 0 ? column : Schedule(column.Sortie, column.Credit, wait), next);
            }
            if (!plans.Any(p => p.Days == end)) continue;
            if (plans.Count == options.Count && plans.All(p => p.Risk is null)) return window;
            long credit = Delivered(window, assault.Policy);
            if (credit < value) continue;
            best = window;
            value = credit;
        }
        return best;
    }

    private static int EscortLead(int rallyDay) => rallyDay switch
    {
        <= 10 => 2,
        <= 20 => 3,
        <= 30 => 5,
        _ => 7
    };

    private AssaultColumn Schedule(Sortie sortie, long credit, int wait)
    {
        var command = sortie.Command;
        int lead = command.Policies == EscortPolicies ? Math.Min(wait, EscortLead(sortie.Route.Days + wait)) : 0;
        wait -= lead;
        if (wait is > 0 and <= MaxDepartureDelay)
            sortie = sortie with { Command = command with { DepartureDelayDays = wait } };
        return new(sortie, credit, risks.AttackRisk(sortie, wait), wait) { Lead = lead };
    }

    // Validate the current orders first. Future departures reserve troops and
    // officers in the preview but never enter the simulation until their turn.
    private List<PreparedDeployment>? Prepare(List<AssaultColumn> plans, Sortie? cover)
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

    private ImmutableArray<CampaignDeparture> Pending(List<AssaultColumn> plans)
    {
        return [.. plans.Where(p => p.Deferred).Select(p => new CampaignDeparture(
            p.Command.SettlementId, p.Command.Soldiers, p.Command.OfficerIds,
            forces.World.Clock.DayNumber + p.Delay, p.Days, p.Command.Waypoint))];
    }

    // Only a still-marching army can call up its partners. Loss of a base,
    // a threatened reserve or a missed rendezvous returns the plan for review.
    internal Proposal? Resume(Campaign campaign, IReadOnlyDictionary<int, Post> posts, out bool attempted)
    {
        attempted = false;
        if (forces.GetSettlement(campaign.TargetId) is not { } target || !forces.Target(target) ||
            target.OwnerId != campaign.OpponentId || orders.AbandonedTargets.Contains(target.Id)) return null;
        long today = forces.World.Clock.DayNumber;
        if (estimates.Rendezvous(target, campaign.RallyUnitIds) is not { } rendezvous) return null;
        var (arrival, deadline) = rendezvous;
        var policy = strategy.PolicyFor(target);
        var need = estimates.Forecast(target, arrival).Requirements(policy);
        var window = new Window(arrival);
        var plans = window.Columns;
        var wave = new AssaultWave(need.Support.Mix, new(int.MaxValue, deadline), need.Defense - target.Soldiers);
        foreach (var part in campaign.Pending)
        {
            if (!posts.TryGetValue(part.HomeId, out var post) || post.Threat > 0 ||
                post.Place.Morale < AttackMorale || !forces.CanStartSettlementWork(part.HomeId) ||
                window.Budget.Remaining(post.Place) - post.Hold(target.Id) < part.Soldiers ||
                window.Budget.Residents(post) <= part.OfficerIds.Length && !formations.CanVacate(post.Place, part.Soldiers))
                return null;
            var people = forces.CommandersAt(part.HomeId).Where(p => part.OfficerIds.Contains(p.Id)).ToArray();
            if (people.Length != part.OfficerIds.Length || post.ThreatId != target.Id &&
                post.CommanderId is int guard && part.OfficerIds.Contains(guard)) return null;
            var sortie = formations.ResumeAssault(post.Place, people, part.Soldiers, target,
                forces.OffensiveFunds - window.Budget.Cost.Funds, wave, part.Waypoint);
            if (sortie is null || sortie.Command.Soldiers != part.Soldiers) return null;
            int days = sortie.Route.Days;
            if (wave.Miss(days) > 0) return null;
            var credit = approaches.MarchCredit(post.Place, target, part.Soldiers, days, false);
            var column = Schedule(sortie, credit, wave.Timing.Wait(days, arrival));
            // A stalled lead may not keep the base reserved past the planned
            // contact day. A late partner can still join a surviving lead.
            if (column.Deferred && today >= part.DepartureDay + part.MarchDays)
                return null;
            window.Add(post.Place, column, Include(window, post.Place, sortie));
            wave = wave.Add(sortie, forces.IsSiege(sortie.Command.FormationId, sortie.Route.EndsOnWater));
        }
        int contact = plans.Max(p => p.RallyDay);
        if (contact != arrival) need = estimates.Forecast(target, contact).Requirements(policy);
        var reserve = RemainingReserve(campaign, posts, window.Budget, need.Advantage - window.Forecast.Soldiers);
        long strength = window.Forecast.Soldiers + reserve.Sum(r => (long)r.Soldiers);
        if (!window.Budget.Cost.Covered(forces.Economy.Budget()) ||
            !need.Satisfied(strength, Delivered(window, policy), contact, false)) return null;
        attempted = plans.Any(p => !p.Deferred);
        if (Prepare(plans, null) is not { } ready) return null;
        // Keep the original contact day as the limit on further postponements.
        return new(ready, [.. campaign.Pending.Where((_, index) => plans[index].Deferred)], reserve, window.Forecast, need);
    }

    private ImmutableArray<CampaignReserve> RemainingReserve(Campaign campaign, IReadOnlyDictionary<int, Post> posts,
        DepartureBudget budget, long missing)
    {
        if (missing <= 0 || campaign.Reserves.IsEmpty) return [];
        var result = ImmutableArray.CreateBuilder<CampaignReserve>();
        foreach (var reserve in campaign.Reserves)
        {
            int home = reserve.HomeId;
            if (!posts.TryGetValue(home, out var post) || post.Threat > 0 || post.Place.Morale < AttackMorale ||
                !forces.CanStartSettlementWork(home) || post.CommanderId == reserve.CommanderId && post.ThreatId != campaign.TargetId ||
                forces.CommandersAt(home).FirstOrDefault(o => o.Id == reserve.CommanderId) is not { } commander) continue;
            if (budget.Residents(post) <= 1) continue;
            long free = budget.Remaining(post.Place) - post.Hold(campaign.TargetId);
            long amount = Math.Min(Math.Min(free, missing), Math.Min(reserve.Soldiers, forces.Capacity(commander)));
            if (amount <= 0) continue;
            result.Add(reserve with { Soldiers = (uint)amount });
            budget.Reserve(post.Place, (uint)amount, 1);
            missing -= amount;
            if (missing == 0) break;
        }
        return result.ToImmutable();
    }

    // Reserve command capacity before selecting companions. A failed or
    // unaffordable allocation cannot be recycled as campaign depth.
    private ImmutableArray<CampaignReserve> ReservesFor(Assault assault, long missing,
        List<AssaultColumn>? plans = null, Sortie? cover = null)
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
                officers = officers.Skip(assigned).Where(o => !plans.Any(c => c.Command.OfficerIds.Contains(o.Id))).ToArray();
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
        ImmutableArray<CampaignReserve> Reserves, WaveForecast Forecast, AssaultNeed Need)
    {
        internal bool Uses(int home) => Ready.Any(p => p.Command.SettlementId == home) ||
            Pending.Any(p => p.HomeId == home) || Reserves.Any(p => p.HomeId == home);
    }

    internal Proposal? Review(Assault assault, Reserves? reserves)
    {
        var target = assault.Target;
        var support = assault.Need.Support;
        bool reinforcing = support.Total > 0;
        var wave = new AssaultWave(support.Mix, assault.Timing, assault.ExpectedRelief,
            Detachment: assault.Columns is [var single] &&
                assaults.CanDetach(target, single, assault.Need, assault.ExpectedRelief));
        long allocated = assault.Forecast.Soldiers;
        var reserve = ReservesFor(assault, assault.Need.Advantage - allocated);
        var reserved = new HashSet<int>();
        foreach (var part in reserve) reserved.Add(part.CommanderId);
        var options = waves.FormColumns(target, assault.Directed, assault.Columns, wave, forces.OffensiveFunds, reserved);
        if (options.Count == 0) { orders.Send(null); return null; }
        if (SelectWave(options, assault) is not { } window) return null;
        var plans = window.Columns;

        Sortie? cover = null;
        if (!reinforcing && reserves is { Origins.Count: > 1 } && plans.Count < orders.Remaining)
        {
            long money = forces.OffensiveFunds - window.Budget.Cost.Funds;
            if (money >= 0 && assaults.SelectPinningTarget(target, plans) is { } screen)
                cover = waves.PinningAttack(screen, reserves.For(screen.Site), plans, money);
            if (cover is not null && !Include(window, forces.GetSettlement(cover.Command.SettlementId)!, cover)
                .Covered(forces.Economy.Budget())) cover = null;
        }
        var prepared = Prepare(plans, cover);
        if (prepared is null) { orders.Send(null); return null; }
        long total = Delivered(window, assault.Policy, cover);
        var forecast = window.Forecast;
        int arrival = forecast.Contact;
        var actual = estimates.Forecast(target, arrival, opening: true, forecast.FirstRisk).Requirements(assault.Policy);
        long committed = forecast.Soldiers;
        long omitted = allocated - committed;
        bool deferred = plans.Any(p => p.Deferred);
        if (omitted != 0 || actual.Advantage != assault.Need.Advantage || cover is not null)
            reserve = ReservesFor(assault, actual.Advantage - committed, plans, cover);
        if (!actual.Satisfied(committed + reserve.Sum(r => (long)r.Soldiers), total, arrival, assault.Directed)) return null;
        if (prepared.Count == 0 || prepared.Count > orders.Remaining) return null;
        return new(prepared, deferred ? Pending(plans) : [], reserve, forecast, actual);
    }
}
