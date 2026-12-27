using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed record RequestGoal(AttackRequestState Request, SettlementState Target, long Expiry,
    AttackRequestReview? Trace);

internal sealed record RequestProposal(int Home, DeployUnitCommand? Command, AttackCandidate? Trace);

// This planner estimates an obligation and proposes a direct column. Campaign
// selection owns the decision to spend a source and issue the order.
internal sealed class AttackRequestPlanner(CorpsForces forces, AttackSources sources,
    MarchApproach approaches, MarchRiskEvaluator risks, AssaultEstimate estimates,
    FormationPlanner formations, OffensiveStrategy strategy, AssaultPlanner assaults)
{
    internal RequestGoal? Review()
    {
        if (forces.AttackRequest is not { } request ||
            !forces.World.Forces.Any(f => f.Id == request.RequesterForceId && !f.IsEliminated) ||
            forces.GetSettlement(request.TargetSettlementId) is not { } target ||
            target.OwnerId != request.TargetForceId || !forces.Target(target)) return null;

        long expiry = 10L * request.RemainingXun;
        var trace = forces.Diagnostics?.Review(forces, request, expiry);
        if (!estimates.CanFulfill(target, expiry, trace)) return new(request, target, expiry, trace);
        trace?.Assessment = RequestAssessment.Covered;
        return null;
    }

    internal IEnumerable<RequestProposal> Proposals(RequestGoal goal, RequestAllocation allocation,
        CampaignTurn turn, Assemblies? assemblies)
    {
        var target = goal.Target;
        var policy = strategy.PolicyFor(target);
        long money = forces.OffensiveFunds;
        foreach (var place in forces.WorkSources.OrderBy(s => forces.MarchDays(s, target))
            .ThenByDescending(s => s.Soldiers).ThenBy(s => s.Id))
        {
            var trace = forces.Diagnostics?.Consider(forces, target, goal.Request, place);
            if (allocation.Sources.Contains(place.Id) || turn.Occupied.Contains(place.Id) ||
                assemblies?.Holds(place.Id, null, target.Id) == true)
            {
                trace?.Assessment = AttackAssessment.Reserved;
                continue;
            }
            if (sources.ForRequest(place, target.Id, trace) is not { } source) continue;
            trace?.Available = source.Available;
            if (approaches.Approach(source, target, null) is not { } approach)
            {
                trace?.Assessment = AttackAssessment.NoApproach;
                continue;
            }
            var forecast = estimates.Forecast(target, approach.Days, opening: true, approach.Risk);
            var need = forecast.Requirements(policy);
            long demand = assaults.OpeningDemand(target, approach, policy, need, money);
            long left = Math.Max(demand, need.Minimum);
            trace?.Forecast = AttackForecast.From(approach.Days, forecast, need, policy);
            trace?.RecordDemand(money, demand, left);
            uint soldiers = assaults.ColumnSize(approach, left);
            trace?.Planned = soldiers;
            if (soldiers == 0)
            {
                trace?.Assessment = AttackAssessment.NoColumn;
                continue;
            }
            long relief = need.Defense - target.Soldiers;
            bool light = assaults.CanDetach(target, new(approach, soldiers), need, relief);
            var timing = new AssaultTiming(0, (int)Math.Min(int.MaxValue, goal.Expiry - 1));
            var plan = formations.Assault(place, source.Officers, soldiers, target, money,
                new(default, timing, relief, Detachment: light), approach.Waypoint, approach.Risk);
            if (plan is null)
            {
                trace?.Assessment = AttackAssessment.FormationFailed;
                yield return new(place.Id, null, trace);
                continue;
            }
            int days = plan.Route.Days;
            trace?.MarchDays = days;
            if (days >= goal.Expiry)
            {
                trace?.Assessment = AttackAssessment.TooLate;
                continue;
            }
            if (!forces.Force.IsBarbarian && risks.AttackRisk(plan) is { } risk)
            {
                var exposure = new WaveExposure();
                exposure.Add(risk, 0, plan.Command.Soldiers);
                if (exposure.EffectiveCredit(plan.Command.Soldiers, policy) < MinimumAttack(place))
                {
                    trace?.Assessment = AttackAssessment.RouteRisk;
                    continue;
                }
            }
            int duration = days + ReinforcementWindow;
            if (!forces.Force.IsBarbarian && !new DepartureBudget(duration).Including(place,
                plan.Command.Soldiers, formations.Cost(plan.Command), duration).Covered(forces.Economy.Budget()))
            {
                trace?.Assessment = AttackAssessment.InsufficientSupply;
                continue;
            }
            trace?.Assessment = AttackAssessment.Proposed;
            yield return new(place.Id, plan.Command, trace);
        }
    }
}
