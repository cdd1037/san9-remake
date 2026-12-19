using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class WavePlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, AssaultEstimate estimates,
    TacticSelection selection, FormationPlanner formations, MarchApproach approaches)
{
    private static long ScreenDeadline(List<Column> plans, int site)
    {
        long deadline = long.MaxValue;
        foreach (var (sortie, _, risk) in plans)
            if (risk?.Sites.TryGetValue(site, out var hit) == true)
                deadline = Math.Min(deadline, hit.First + sortie.Command.DepartureDelayDays);
        return deadline == long.MaxValue ? 0 : deadline;
    }

    private Sortie? PinningAttack(SettlementState target, Reserves reserves, List<Column> plans, long money)
    {
        if (target.OwnerId is null || money < 0) return null;
        Exposure? worst = null;
        foreach (var (plan, credit, risk) in plans)
        {
            if (risk?.Strongest is not { } hit || hit.Guard < credit / 2 || hit.Guard <= (worst?.Guard ?? 0) ||
                hit.Battery.Site.OwnerId != target.OwnerId) continue;
            worst = hit;
        }
        if (worst is null) return null;
        var cover = worst.Battery.Site;
        long deadline = ScreenDeadline(plans, cover.Id);
        if (deadline <= 0 || orders.AbandonedTargets.Contains(cover.Id) || battlefield.Committed(cover, (int)deadline).Total > 0) return null;
        long required = estimates.PolicyFor(cover).MinimumWave(battlefield.Defense(cover));
        var candidates = reserves.For(cover).Where(o => o.Potential >= required && forces.CanStage(o.Place, cover, false) &&
                !plans.Any(p => p.Sortie.Command.SettlementId == o.Place.Id) && !battlefield.IsAttackDestination(o.Place.Id))
            .OrderBy(o => navigation.TravelEstimate(o.Place, cover, o.Formations)).ThenByDescending(o => o.Potential);
        foreach (var origin in candidates)
        {
            if (navigation.TravelEstimate(origin.Place, cover, origin.Formations) > deadline) break;
            if (Math.Min(origin.Potential, forces.Capacity(origin.Officers[0])) < required ||
                approaches.AttackTargetAlongRoute(origin.Place, cover, out _)?.Id != cover.Id) continue;
            var members = selection.AttackPeople(origin.Officers, false, coordinated: true);
            var attack = formations.PlanSortie(origin.Place, members, (uint)origin.Potential,
                new(MilitaryOrderKind.AttackSettlement, null, cover.Id), cover, null, false, false, 0, money);
            if (attack is null || attack.Route.Days > deadline || attack.Command.Soldiers < required ||
                attack.Route.Obstacle || risks.AssessMarch(origin.Place, cover.Id, attack.Route, attack.Command.FormationId,
                    attack.Command.NavalFormationId, attack.Command.Soldiers, members.Max(p => forces.Ability(p).Leadership)) is not null)
                continue;
            return attack;
        }
        return null;
    }

    private List<Column> FormColumns(SettlementState target, List<Allocation> allocations, AssaultWave wave,
        bool directed, long money)
    {
        var plans = new List<Column>(allocations.Count);
        var reserved = new HashSet<int>();
        long spent = 0;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        for (int i = 0; i < allocations.Count; i++)
        {
            var allocation = allocations[i];
            var source = allocation.Source;
            var origin = source.Origin;
            // A cash-limited opening leaves the next commander available for a
            // follow-up instead of spending that officer as a companion.
            int remaining = 0;
            for (int j = i + 1; j < allocations.Count; j++)
                if (allocations[j].Source == source) remaining++;
            if (origin.Place.Soldiers - origin.Reserve - origin.Potential >= MinimumAttack(origin.Place) &&
                spent + (remaining + 2) * formations.DeploymentCost(origin.Formations) > money) remaining++;
            var available = origin.Officers.Where(p => !reserved.Contains(p.Id)).ToArray();
            var members = selection.AttackPeople(available, false, remaining, coordinated: true);
            if (members.Length == 0) continue;
            var plan = formations.PlanSortie(origin.Place, members, allocation.Soldiers, order, target, null, false, false, 0,
                money - spent, wave, source.Waypoint);
            if (plan is null) { orders.Send(null); continue; }
            var command = plan.Command;
            var risk = risks.AssessMarch(origin.Place, target.Id, plan.Route, command.FormationId, command.NavalFormationId,
                command.Soldiers, members.Max(m => forces.Ability(m).Leadership));
            plans.Add(new(plan, approaches.MarchCredit(origin.Place, target, command.Soldiers, plan.Route.Days, directed), risk));
            wave = wave.Add(plan, forces.IsSiege(plan.Command.FormationId) && !plan.Route.EndsOnWater);
            reserved.UnionWith(plan.Command.OfficerIds);
            spent += formations.DeploymentCost((plan.Command.FormationId, plan.Command.NavalFormationId));
        }
        return plans;
    }

    private sealed record Column(Sortie Sortie, long Credit, MarchRisk? Risk)
    {
        internal int Days => Sortie.Route.Days;
        internal DeployUnitCommand Command => Sortie.Command;
        internal int Arrival => Days + Command.DepartureDelayDays;
        internal int Wait(int end, bool reinforcing) => reinforcing || Sortie.Occupation ? 0 : Math.Clamp(end - Days, 0, 9);
    }

    // One risk calculation for comparing windows and checking the actually prepared orders.
    private long Delivered(List<Column> plans, AssaultPolicy policy, Sortie? screen = null)
    {
        long credit = 0;
        WaveExposure? exposure = null;
        foreach (var column in plans)
        {
            credit += column.Credit;
            if (column.Risk is null) continue;
            (exposure ??= new()).Add(column.Risk, column.Command.DepartureDelayDays, column.Credit);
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

    // At most five different arrivals. Try the whole wave first. A shorter
    // approach can still succeed when the army cannot feed a distant column.
    private (List<Column> Columns, CampaignCost Cost) SelectWave(List<Column> options, Assault assault, int span, bool reinforcing)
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
                if (column.Days < end - span || column.Days > end) continue;
                var next = Include(cost, column.Sortie, plans);
                if (account is not null)
                {
                    if (!next.Covered(account)) continue;
                    if (plans.Count > 0 && !next.Covered(account, 2) &&
                        Delivered(plans, assault.Policy) >= assault.Required) continue;
                }
                plans.Add(Schedule(column, end, reinforcing));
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

    private Column Schedule(Column column, int end, bool reinforcing)
    {
        int wait = column.Wait(end, reinforcing);
        if (wait == column.Command.DepartureDelayDays) return column;
        var command = column.Command with { DepartureDelayDays = wait };
        var home = forces.GetSettlement(command.SettlementId)!;
        var risk = risks.AssessMarch(home.Morale, command.Order.SettlementId!.Value, column.Sortie.Route, command.FormationId,
            command.NavalFormationId, command.Soldiers, command.OfficerIds.Max(id => forces.Abilities[id].Leadership), departureDelay: wait);
        return column with { Sortie = column.Sortie with { Command = command }, Risk = risk };
    }

    // A refusal can change departure dates and even remove the only exposed
    // column. Rebuild a batch only after removing a rejected order.
    private List<(PreparedDeployment Ready, long Credit)> PrepareWave(List<Column> plans, bool reinforcing,
        ref Sortie? cover, out PreparedDeployment? screen)
    {
        var prepared = new List<(PreparedDeployment, long)>(plans.Count);
        screen = null;
        while (plans.Count > 0)
        {
            var batch = orders.PrepareDeployments();
            screen = null;
            if (cover is not null && (ScreenDeadline(plans, cover.Command.Order.SettlementId!.Value) < cover.Route.Days ||
                batch.TryPrepare(cover.Command, out screen) != CommandRejection.None)) cover = null;
            prepared.Clear();
            foreach (var plan in plans)
            {
                if (batch.TryPrepare(plan.Command, out var ready) != CommandRejection.None) break;
                prepared.Add((ready!, plan.Credit));
            }
            if (prepared.Count == plans.Count) break;
            orders.Send(null);
            plans.RemoveAt(prepared.Count);
            if (plans.Count == 0) break;
            int end = plans.Max(p => p.Days);
            for (int i = 0; i < plans.Count; i++) plans[i] = Schedule(plans[i], end, reinforcing);
        }
        return prepared;
    }

    internal bool LaunchWave(Assault assault, long demand, long expectedRelief, Reserves? reserves)
    {
        var target = assault.Target;
        bool reinforcing = assault.Support.Total > 0;
        int span = ReinforcementWindow + (reinforcing ? 0 : 9);
        var allocations = estimates.Allocate(target, assault.Sources, demand, assault.Required);
        if (allocations.Count == 0 || allocations.Sum(a => (long)a.Soldiers) < assault.Required) return false;
        var wave = new AssaultWave(assault.Support.Mix, span, expectedRelief);
        var options = FormColumns(target, allocations, wave, assault.Directed, forces.OffensiveFunds);
        var (plans, cost) = SelectWave(options, assault, span, reinforcing);
        if (plans.Count == 0) return false;

        Sortie? cover = null;
        if (!reinforcing && reserves is { Origins.Count: > 1 } && plans.Count < Math.Min(MaximumWaveSize, orders.Remaining))
        {
            cover = PinningAttack(target, reserves, plans, forces.OffensiveFunds - cost.Funds);
            if (cover is not null && !Include(cost, cover, plans).Covered(forces.Economy.Budget())) cover = null;
        }
        var prepared = PrepareWave(plans, reinforcing, ref cover, out var screen);
        if (plans.Count == 0) return false;
        long total = Delivered(plans, assault.Policy, cover);
        int deadline = plans.Min(p => p.Arrival) + ReinforcementWindow;
        var support = battlefield.Committed(target, deadline);
        long required = assault.Policy.MinimumWave(battlefield.Defense(target, deadline)) - support.Total;
        if (total <= 0 || total < required) return false;
        if (screen is not null && (!orders.More || !orders.Send(screen.Command, screen))) return false;
        foreach (var (ready, credit) in prepared)
        {
            if (!orders.More || total < required || forces.GetSettlement(target.Id) is not { } current || !forces.Target(current)) break;
            long sequence = forces.World.Simulation.NextSequence;
            var command = ready.Command with { CommandId = SimulationIdentity.Command(sequence, forces.Owner), Sequence = sequence };
            if (!orders.Send(command, ready)) total -= credit;
        }
        return true;
    }
}
