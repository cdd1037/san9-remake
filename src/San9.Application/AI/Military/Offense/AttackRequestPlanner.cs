using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackRequestPlanner(CorpsForces forces, MilitaryOrders orders, AttackSources sources,
    MarchApproach approaches, MarchRiskEvaluator risks, AssaultEstimate estimates,
    FormationPlanner formations)
{
    internal void FulfillRequest()
    {
        var request = forces.World.Simulation.AttackRequests.FirstOrDefault(r => r.RequestedForceId == forces.Owner && r.RemainingXun > 0);
        if (request is null || !forces.World.Forces.Any(f => f.Id == request.RequesterForceId && !f.IsEliminated) ||
            forces.GetSettlement(request.TargetSettlementId) is not { } target || !forces.Target(target) || target.OwnerId != request.TargetForceId)
            return;
        if (target.Kind != SettlementKind.City && forces.World.Units.Any(u =>
            FieldUnit(u) && u.OwnerId == forces.Owner && u.EffectiveOrder?.SettlementId == target.Id)) return;
        // The obligation is a separate, sequential decision. Never roll a second team after the first met demand.
        int used = 0;
        long assigned = 0;
        foreach (int home in forces.WorkSources.OrderBy(s => forces.MarchDays(s, target) > ResponseDays)
            .ThenByDescending(s => s.Soldiers).Select(s => s.Id).ToArray())
        {
            if (!orders.More || used == 2 || !forces.World.Simulation.AttackRequests.Contains(request) ||
                forces.GetSettlement(request.TargetSettlementId) is not { } current || !forces.Target(current) ||
                current.OwnerId != request.TargetForceId) break;
            var place = forces.WorkSources.FirstOrDefault(s => s.Id == home);
            if (place is null || sources.ForRequest(place, current.Id) is not { } source ||
                approaches.Approach(source, current, null) is not { } approach) continue;
            var policy = estimates.PolicyFor(current);
            var need = estimates.Assess(current, policy, approach.Days, opening: true, approach.Risk);
            var demand = estimates.OpeningDemand(current, approach, policy, need);
            long relief = need.Defense - current.Soldiers;
            // Fulfill a promise once even if others have already arrived. Only count
            // accepted contributions and avoid charging our own new column twice.
            long left = Math.Max(demand, need.Minimum) - Math.Max(0, assigned - need.Support.Own);
            if (assigned > 0 && left <= 0) break;
            uint soldiers = estimates.ColumnSize(approach, left);
            if (soldiers == 0) continue;
            used++;
            long money = forces.Corps.Treasury.Money;
            bool light = estimates.CanDetach(current, new(approach, soldiers), need, relief);
            var members = formations.AssaultTeam(place, source.Officers, soldiers, money, light, request: true);
            var plan = formations.PlanSortie(place, members, soldiers,
                new(MilitaryOrderKind.AttackSettlement, null, current.Id), current, null, false, false, 0,
                money, new(default, default, relief, Detachment: light), approach.Waypoint);
            // The promise fixes the destination. Never redirect this order to a different city.
            if (!forces.Force.IsBarbarian && plan is not null && risks.AssessMarch(place, current.Id, plan.Route,
                plan.Command.FormationId, plan.Command.NavalFormationId, plan.Command.Soldiers,
                members.Max(m => forces.Ability(m).Leadership)) is { } risk)
            {
                var exposure = new WaveExposure();
                exposure.Add(risk, 0, plan.Command.Soldiers);
                if (exposure.EffectiveCredit(plan.Command.Soldiers, policy) < MinimumAttack(place)) continue;
            }
            if (orders.Send(plan?.Command))
                assigned += plan!.Command.Soldiers;
        }
    }
}
