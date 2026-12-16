using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackRequestPlanner(CorpsForces forces, MilitaryOrders orders, AttackSources sources,
    MarchApproach approaches, MarchRiskEvaluator risks, AssaultEstimate estimates, TacticSelection selection,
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
                current.OwnerId != request.TargetForceId || assigned > 2 * estimates.Demand(current)) break;
            var place = forces.WorkSources.FirstOrDefault(s => s.Id == home);
            if (place is null || sources.ForRequest(place, current.Id) is not { } source ||
                approaches.Approach(source, current, null) is not { } approach) continue;
            used++;
            var members = selection.AttackPeople(source.Officers, true);
            var plan = formations.PlanSortie(place, members, (uint)source.Potential,
                new(MilitaryOrderKind.AttackSettlement, null, current.Id), current, null, false, false, 0,
                forces.Corps.Treasury.Money, waypoint: approach.Waypoint);
            // The promise fixes the destination. Never redirect this order to a different city.
            if (!forces.Force.IsBarbarian && plan is not null && risks.AssessMarch(place, current.Id, plan.Route,
                plan.Command.FormationId, plan.Command.NavalFormationId, plan.Command.Soldiers,
                members.Max(m => forces.Ability(m).Leadership)) is { } risk)
            {
                var exposure = new WaveExposure();
                exposure.Add(risk, 0, plan.Command.Soldiers);
                if (exposure.EffectiveCredit(plan.Command.Soldiers, estimates.PolicyFor(current)) < MinimumAttack(place)) continue;
            }
            if (orders.Send(plan?.Command))
                assigned += plan!.Command.Soldiers;
        }
    }
}
