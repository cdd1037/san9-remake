using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private void Deploy()
    {
        bool cross = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsRelief;
        var rejectedPlans = new List<DeployUnitCommand>();
        while (More)
        {
            var threatened = Places.Where(s => Pressure(s.Id, Advanced).Any(u => Opponent(u.OwnerId)))
                .Select(s => s.Id).ToHashSet();
            var plans = Interceptions(threatened, defending: true)
                .Concat(BreakSieges(cross))
                .Concat(Interceptions(threatened, defending: false))
                .Concat(Reinforcements(cross));
            bool attempted = false;
            foreach (var plan in plans)
            {
                if (plan is null)
                {
                    Send(null);
                    if (!More) break;
                    continue;
                }
                if (rejectedPlans.Any(previous => SameDeployment(previous, plan))) continue;
                attempted = true;
                if (Send(plan)) rejectedPlans.Clear();
                else rejectedPlans.Add(plan);
                break; // Re-evaluate available officers and coverage after every submission.
            }
            if (!attempted) break;
        }
    }

    // Identity/sequence are envelopes; rejection reuse depends on the full plan and the exact world above.
    private static bool SameDeployment(DeployUnitCommand first, DeployUnitCommand second) =>
        first.SettlementId == second.SettlementId && first.Soldiers == second.Soldiers &&
        first.FormationId == second.FormationId && first.NavalFormationId == second.NavalFormationId &&
        first.Order == second.Order && first.DepartureDelayDays == second.DepartureDelayDays &&
        first.Waypoint == second.Waypoint && first.Policies == second.Policies && first.ConfirmAttack == second.ConfirmAttack &&
        first.OfficerIds.AsSpan().SequenceEqual(second.OfficerIds.AsSpan()) &&
        first.Tactics.Count == second.Tactics.Count && first.Tactics.All(p => second.Tactics.TryGetValue(p.Key, out var tactic) && tactic == p.Value) &&
        first.Positions.Count == second.Positions.Count && first.Positions.All(p => second.Positions.TryGetValue(p.Key, out var position) && position == p.Value);

    private int ThreatScore(UnitState unit) => Policy.Formations.FirstOrDefault(p => p.Value == unit.FormationId).Key switch
    {
        OriginalAiFormationRole.Mobile => 80,
        OriginalAiFormationRole.Crossbow => 160,
        OriginalAiFormationRole.MixedRanged => 120,
        OriginalAiFormationRole.SiegeTower => 280,
        OriginalAiFormationRole.Ram => 200,
        OriginalAiFormationRole.Catapult => 240,
        _ => 40
    };

    private static MilitaryOrder Intercept(UnitState target) =>
        new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = target.Id };

    private IEnumerable<DeployUnitCommand?> Interceptions(HashSet<int> threatened, bool defending)
    {
        var builders = defending ? [] : World.Units.Where(u => DeploymentCandidate(u) &&
            u.EffectiveOrder?.Kind == MilitaryOrderKind.Construct && Opponent(u.OwnerId)).ToArray();
        if (!defending && builders.Length == 0) yield break;
        foreach (var source in Places)
        {
            if (threatened.Contains(source.Id) != defending || source.ConfusionDaysRemaining > 0 ||
                source.Soldiers < 20000 || People(source.Id).Length < 2) continue;
            var enemies = defending ? Pressure(source.Id, Advanced) : builders;
            var candidates = new List<(UnitState Unit, int Days, long Covered)>();
            foreach (var enemy in enemies)
            {
                if (!Opponent(enemy.OwnerId) || rules.RegionAt(enemy.Position) is not int region || !Local(source.Id, region) ||
                    Assigned(enemy.Id) >= enemy.Soldiers) continue;
                int? days = defending ? ApproachDays(enemy, source.Id) :
                    AttackFormation(source.Id) is { } pair ?
                        RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), Policies())?.Days + enemy.DepartureDaysRemaining : null;
                if (days is int eta && eta < ResponseDays) candidates.Add((enemy, eta, Assigned(enemy.Id)));
            }
            if (candidates.Count == 0) continue;
            int nearby = Pressure(source.Id).Count(u => ApproachDays(u, source.Id) < 8);
            long reserve = 8000 + Math.Min(20000, 4000 * nearby);
            if (source.Soldiers - reserve < 8000) continue;
            foreach (var candidate in candidates.OrderBy(c => c.Covered > 0)
                .ThenBy(c => c.Days - (defending ? ThreatScore(c.Unit) : 0)))
            {
                int wait = defending ? Math.Max(0, candidate.Days - 10) : candidate.Unit.DepartureDaysRemaining;
                yield return Counterattack(source, candidate.Unit, reserve, wait, defending, defending ? int.MaxValue : ResponseDays);
            }
        }
    }

    private DeployUnitCommand? Counterattack(SettlementState source, UnitState target, long reserve, int wait, bool clear, int deadline = int.MaxValue)
    {
        long need = target.Soldiers - Assigned(target.Id);
        if (need <= 0 || source.Soldiers - reserve < 8000) return null;
        var people = CommandersAt(source.Id);
        if (people.Length < 2) return null;
        int count = Math.Min(5, people.Length / 2);
        var members = new[] { people[0] }.Concat(people.Skip(1)
            .OrderBy(p => PersonnelRulebook.AffinityDistance(p, people[0])).Take(count - 1)).ToArray();
        long soldiers = Math.Min(source.Soldiers - reserve, Math.Min(25000, Capacity(people[0])));
        soldiers = Math.Min(soldiers, Math.Max(8000, need));
        if (soldiers < 8000) return null;
        var plan = PlanSortie(source, members, (uint)soldiers, Intercept(target), null, target, true, false, wait,
            Corps.Treasury.Money);
        if (plan is null || plan.Route.Days >= deadline || clear && (plan.Route.Obstacle || plan.Route.HostileBuilding)) return null;
        return plan.Command;
    }

    private IEnumerable<DeployUnitCommand> BreakSieges(bool cross)
    {
        foreach (var enemy in World.Units)
        {
            if (!DeploymentCandidate(enemy) || enemy.EffectiveOrder is not
                { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } ||
                engine.GetSettlement(id) is not { } home || home.OwnerId != Owner || !CanReceive(home) ||
                !cross && !Direct(home) || !Opponent(enemy.OwnerId) ||
                !OrderQuery.IsUnansweredSiege(enemy.Id, id) || Assigned(enemy.Id) >= enemy.Soldiers) continue;
            // A large garrison is no defense against a unit it cannot hit. Send a field unit to that
            // attacker, not another column into the garrison. Do not strip a second threatened place.
            var choices = new List<(SettlementState Source, long Reserve, int Days)>();
            foreach (var source in Places)
            {
                if (source.ConfusionDaysRemaining > 0 || source.Soldiers < 16000 ||
                    People(source.Id).Length < 2 || !Local(source.Id, id)) continue;
                if (source.Id != id && (Pressure(source.Id, Advanced).Length > 0 || IsAttackDestination(source.Id) ||
                    !engine.CanStartSettlementWork(source.Id))) continue;
                // The standing convoy target is not a field reserve. A nearby city can send help
                // while retaining half its garrison against its own front.
                long reserve = source.Id == id ? 8000 : Math.Max(10000L, source.Soldiers / 2);
                if (source.Soldiers - reserve < 8000 || AttackFormation(source.Id) is not { } pair ||
                    TravelEstimate(source, home, pair) >= ResponseDays ||
                    RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), Policies()) is not
                        { Days: < ResponseDays, Obstacle: false, HostileBuilding: false } route) continue;
                choices.Add((source, reserve, route.Days));
            }
            foreach (var option in choices.OrderBy(c => c.Days).ThenByDescending(c => c.Source.Soldiers - c.Reserve))
                if (Counterattack(option.Source, enemy, option.Reserve, 0, true, ResponseDays) is { } plan) yield return plan;
        }
    }
}
