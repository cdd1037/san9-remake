using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackRequestPlanner(CorpsForces forces, MilitaryOrders orders, AttackSources sources,
    MarchApproach approaches, MarchRiskEvaluator risks, AssaultEstimate estimates,
    FormationPlanner formations, OffensiveStrategy strategy, AssaultPlanner assaults)
{
    internal void FulfillRequest()
    {
        var request = forces.World.Simulation.AttackRequests.FirstOrDefault(r => r.RequestedForceId == forces.Owner && r.RemainingXun > 0);
        if (request is null || !forces.World.Forces.Any(f => f.Id == request.RequesterForceId && !f.IsEliminated) ||
            forces.GetSettlement(request.TargetSettlementId) is not { } target || !forces.Target(target) || target.OwnerId != request.TargetForceId)
            return;
        if (target.Kind != SettlementKind.City && forces.World.Units.Any(u =>
            FieldUnit(u) && u.OwnerId == forces.Owner && u.EffectiveOrder?.SettlementId == target.Id)) return;
        // The obligation is a separate, sequential decision. Never assemble a second team after the first met demand.
        int used = 0;
        long assigned = 0;
        foreach (int home in forces.WorkSources.OrderBy(s => forces.MarchDays(s, target) > ResponseDays)
            .ThenByDescending(s => s.Soldiers).Select(s => s.Id).ToArray())
        {
            if (!orders.More || used == 2 || !forces.World.Simulation.AttackRequests.Contains(request) ||
                forces.GetSettlement(request.TargetSettlementId) is not { } current || !forces.Target(current) ||
                current.OwnerId != request.TargetForceId) break;
            var place = forces.WorkSources.FirstOrDefault(s => s.Id == home);
            if (place is null) continue;
            var trace = forces.Diagnostics?.Consider(forces, current, request, place);
            if (sources.ForRequest(place, current.Id, trace) is not { } source) continue;
            trace?.Available = source.Available;
            if (approaches.Approach(source, current, null) is not { } approach)
            {
                trace?.Assessment = AttackAssessment.NoApproach;
                continue;
            }
            var policy = strategy.PolicyFor(current);
            var forecast = estimates.Forecast(current, approach.Days, opening: true, approach.Risk);
            var need = forecast.Requirements(policy);
            long money = forces.Corps.Treasury.Money;
            var demand = assaults.OpeningDemand(current, approach, policy, need, money);
            long relief = need.Defense - current.Soldiers;
            // Fulfill a promise once even if others have already arrived. Only count
            // accepted contributions and avoid charging our own new column twice.
            long left = Math.Max(demand, need.Minimum) - Math.Max(0, assigned - need.Support.Own);
            trace?.Forecast = AttackForecast.From(approach.Days, forecast, need, policy);
            trace?.RecordDemand(money, demand, left, assigned);
            if (assigned > 0 && left <= 0)
            {
                trace?.Assessment = AttackAssessment.DemandMet;
                break;
            }
            uint soldiers = assaults.ColumnSize(approach, left);
            trace?.Planned = soldiers;
            if (soldiers == 0)
            {
                trace?.Assessment = AttackAssessment.NoColumn;
                continue;
            }
            used++;
            bool light = assaults.CanDetach(current, new(approach, soldiers), need, relief);
            var plan = formations.Assault(place, source.Officers, soldiers, current, money,
                new(default, default, relief, Detachment: light), approach.Waypoint);
            trace?.MarchDays = plan?.Route.Days;
            // The promise fixes the destination. Never redirect this order to a different city.
            if (!forces.Force.IsBarbarian && plan is not null && risks.AttackRisk(plan) is { } risk)
            {
                var exposure = new WaveExposure();
                exposure.Add(risk, 0, plan.Command.Soldiers);
                if (exposure.EffectiveCredit(plan.Command.Soldiers, policy) < MinimumAttack(place))
                {
                    trace?.Assessment = AttackAssessment.RouteRisk;
                    continue;
                }
            }
            bool accepted = orders.Send(plan?.Command);
            trace?.Assessment = accepted ? AttackAssessment.Accepted :
                plan is null ? AttackAssessment.FormationFailed : AttackAssessment.Rejected;
            if (accepted) assigned += plan!.Command.Soldiers;
        }
    }
}
