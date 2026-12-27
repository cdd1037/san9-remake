using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class WavePlanner(CorpsForces forces, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, FormationPlanner formations, MarchApproach approaches)
{
    internal Sortie? PinningAttack(PinningTarget target, IEnumerable<AttackOrigin> sources,
        List<AssaultColumn> plans, long money)
    {
        var (cover, deadline, required) = target;
        var candidates = sources.Where(o => o.Potential >= required && forces.CanStage(o.Place, cover, false) &&
                !plans.Any(p => p.Sortie.Command.SettlementId == o.Place.Id) && !battlefield.IsAttackDestination(o.Place.Id))
            .OrderBy(o => navigation.TravelEstimate(o.Place, cover, o.Formations)).ThenByDescending(o => o.Potential);
        foreach (var origin in candidates)
        {
            if (navigation.TravelEstimate(origin.Place, cover, origin.Formations) > deadline) break;
            if (Math.Min(origin.Potential, forces.Capacity(origin.Officers[0])) < required ||
                approaches.AttackTargetAlongRoute(origin, cover)?.Id != cover.Id) continue;
            var attack = formations.Pin(origin.Place, origin.Officers, (uint)origin.Potential, cover, money);
            if (attack is null || attack.Route.Days > deadline || attack.Command.Soldiers < required ||
                attack.Route.Obstacle || risks.AttackRisk(attack) is not null)
                continue;
            return attack;
        }
        return null;
    }

    internal List<AssaultColumn> FormColumns(SettlementState target, bool directed, List<Allocation> allocations,
        AssaultWave wave, long money, HashSet<int> reserved)
    {
        var plans = new List<AssaultColumn>(allocations.Count);
        long spent = 0;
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
            var plan = formations.Assault(origin.Place, available, allocation.Soldiers, target,
                money - spent, wave, source.Waypoint, source.Risk, remaining);
            if (plan is null) continue;
            var command = plan.Command;
            long credit = approaches.MarchCredit(origin.Place, target, command.Soldiers, plan.Route.Days, directed);
            plans.Add(new(plan, credit, risks.AttackRisk(plan)));
            wave = wave.Add(plan, forces.IsSiege(plan.Command.FormationId, plan.Route.EndsOnWater));
            reserved.UnionWith(plan.Command.OfficerIds);
            spent += formations.Cost(command);
        }
        return plans;
    }
}
