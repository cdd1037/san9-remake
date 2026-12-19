using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Strategy;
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
        foreach (var column in plans)
            if (column.Risk?.Sites.TryGetValue(site, out var hit) == true)
                deadline = Math.Min(deadline, hit.First + column.Delay);
        return deadline == long.MaxValue ? 0 : deadline;
    }

    internal Sortie? PinningAttack(SettlementState target, Reserves reserves, List<Column> plans, long money)
    {
        if (target.OwnerId is null || money < 0) return null;
        Exposure? worst = null;
        foreach (var (_, credit, risk, _) in plans)
        {
            if (risk?.Strongest is not { } hit || hit.Guard < credit / 2 || hit.Guard <= (worst?.Guard ?? 0) ||
                hit.Battery.Site.OwnerId != target.OwnerId) continue;
            worst = hit;
        }
        if (worst is null) return null;
        var cover = worst.Battery.Site;
        long deadline = ScreenDeadline(plans, cover.Id);
        if (deadline <= 0 || orders.AbandonedTargets.Contains(cover.Id) || battlefield.HasAssault(cover, (int)deadline)) return null;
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

    internal List<Column> FormColumns(Assault assault, AssaultWave wave, long money,
        IReadOnlyList<CampaignReserve> reserves)
    {
        var target = assault.Target;
        var allocations = assault.Columns;
        var plans = new List<Column>(allocations.Count);
        var reserved = new HashSet<int>();
        foreach (var reserve in reserves) reserved.Add(reserve.CommanderId);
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
            if (origin.Available - origin.Potential >= MinimumAttack(origin.Place) &&
                spent + (remaining + 2) * formations.DeploymentCost(origin.Formations) > money) remaining++;
            var available = origin.Officers.Where(p => !reserved.Contains(p.Id)).ToArray();
            var members = formations.AssaultTeam(origin.Place, available, allocation.Soldiers, money - spent, wave.Detachment,
                request: false, remaining);
            if (members.Length == 0) continue;
            var plan = formations.PlanSortie(origin.Place, members, allocation.Soldiers, order, target, null, false, false, 0,
                money - spent, wave, source.Waypoint);
            if (plan is null) continue;
            var command = plan.Command;
            var risk = risks.AssessMarch(origin.Place, target.Id, plan.Route, command.FormationId, command.NavalFormationId,
                command.Soldiers, members.Max(m => forces.Ability(m).Leadership));
            plans.Add(new(plan, approaches.MarchCredit(origin.Place, target, command.Soldiers, plan.Route.Days, assault.Directed), risk));
            wave = wave.Add(plan, forces.IsSiege(plan.Command.FormationId) && !plan.Route.EndsOnWater);
            reserved.UnionWith(plan.Command.OfficerIds);
            spent += formations.DeploymentCost((plan.Command.FormationId, plan.Command.NavalFormationId));
        }
        return plans;
    }

    internal sealed record Column(Sortie Sortie, long Credit, MarchRisk? Risk, int Delay = 0)
    {
        internal int Days => Sortie.Route.Days;
        internal DeployUnitCommand Command => Sortie.Command;
        internal int Arrival => Days + Delay;
        internal bool Deferred => Delay > MaxDepartureDelay;
    }
}
