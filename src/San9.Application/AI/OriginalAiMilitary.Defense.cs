using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private void Deploy()
    {
        bool cross = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsRelief;
        Evacuate();
        var rejectedPlans = new List<DeployUnitCommand>();
        while (More)
        {
            var threatened = Places.Where(s => Pressure(s.Id, Advanced).Any(u => Opponent(u.OwnerId)))
                .Select(s => s.Id).ToHashSet();
            var plans = Interceptions(threatened, defending: true)
                .Concat(BreakSieges(cross))
                .Concat(Interceptions(threatened, defending: false))
                .Concat(Reinforcements(cross))
                .Concat(InterceptPassingArmies(threatened));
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
                // A free route cell may already be occupied at deployment. Keep the original attack.
                bool sent;
                if (plan.Waypoint is null) sent = Send(plan);
                else if (engine.PrepareDeployments(context).TryPrepare(plan, out var prepared) == CommandRejection.None)
                    sent = Send(plan, prepared);
                else sent = Send(plan with { Waypoint = null });
                if (sent) rejectedPlans.Clear();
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

    private int ThreatScore(UnitState unit, SettlementState home) =>
        Breaching(unit.FormationId) && (home.Durability <= home.MaxDurability / 3 || Forecast(home).Breach) ? 320 :
        Policy.Formations.FirstOrDefault(p => p.Value == unit.FormationId).Key switch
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
                source.Soldiers < (defending ? 16000 : 20000) || People(source.Id).Length < 2 || defending && Withdrawing(source)) continue;
            var enemies = defending ? Pressure(source.Id, Advanced) : builders;
            var candidates = new List<(UnitState Unit, int Days, long Covered, int Score, long Focus)>();
            foreach (var enemy in enemies)
            {
                if (!Opponent(enemy.OwnerId) || rules.RegionAt(enemy.Position) is not int region || !Local(source.Id, region)) continue;
                long covered = Assigned(enemy.Id);
                int score = defending ? ThreatScore(enemy, source) : 0;
                if (covered >= enemy.Soldiers && score < 200) continue;
                int? days = defending ? ApproachDays(enemy, source.Id) :
                    AttackFormation(source.Id) is { } pair ?
                        RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), Policies())?.Days + enemy.DepartureDaysRemaining : null;
                if (days is not int eta || eta >= ResponseDays) continue;
                long focus = covered > 0 && score >= 200 && eta < ReinforcementWindow
                    ? FocusSupport(source, enemy, covered) : 0;
                if (covered < enemy.Soldiers || focus > 0) candidates.Add((enemy, eta, covered, score, focus));
            }
            if (candidates.Count == 0) continue;
            var guard = defending ? null : GuardAt(source);
            long reserve = defending ? SortieReserve(source, false) : Math.Max(8000, guard?.Guard ?? 0);
            foreach (var candidate in candidates.OrderBy(c => c.Covered > 0 && c.Focus == 0)
                .ThenBy(c => c.Days - c.Score - (c.Focus > 0 ? 30 : 0)))
            {
                bool breach = defending && Breaching(candidate.Unit.FormationId) && Forecast(source).Breach;
                long keep = breach ? SortieReserve(source, true) : reserve;
                if (source.Soldiers - keep < 8000 || !breach && source.Soldiers < 20000) continue;
                int wait = defending ? Math.Max(0, candidate.Days - 10) : candidate.Unit.DepartureDaysRemaining;
                var command = Counterattack(source, candidate.Unit, keep, wait, defending,
                    defending ? int.MaxValue : ResponseDays, candidate.Focus, guard);
                if (command is not null && defending && candidate.Days >= 5 && candidate.Covered == 0)
                    command = ForwardIntercept(source, candidate.Unit, command);
                yield return command;
            }
        }
    }

    private DeployUnitCommand? Counterattack(SettlementState source, UnitState target, long reserve, int wait, bool clear,
        int deadline = int.MaxValue, long focus = 0, Post? guard = null)
    {
        long need = Math.Max(focus, target.Soldiers - Assigned(target.Id));
        if (need <= 0 || source.Soldiers - reserve < 8000) return null;
        var people = AvailableCommanders(source.Id, guard);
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

    // When the target's immediate defense is covered, a fortress on the enemy
    // approach may intercept instead of waiting for an attack on itself.
    private IEnumerable<DeployUnitCommand> InterceptPassingArmies(HashSet<int> threatened)
    {
        if (Force.IsBarbarian || threatened.Count == 0) yield break;
        foreach (var enemy in World.Units)
        {
            if (!Departed(enemy) || enemy.DepartureDaysRemaining > 0 || enemy.ContactTarget is not null ||
                enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } ||
                !threatened.Contains(target) || !Opponent(enemy.OwnerId) ||
                rules.RegionAt(enemy.Position) is not int region || region == target || threatened.Contains(region) ||
                engine.GetSettlement(region) is not { Soldiers: >= 20000, ConfusionDaysRemaining: 0, Morale: > 0 } gate ||
                !Direct(gate) || !Fortified(gate) || !CanReceive(gate) || People(region).Length < 2 ||
                IsAttackDestination(region) || Assigned(enemy.Id) > 0 ||
                ApproachDays(enemy, target) is not int deadline || deadline <= 1) continue;
            long keep = Math.Max(Reserve(gate), SortieReserve(gate, false));
            var guard = GuardAt(gate, relieving: target);
            keep = Math.Max(keep, guard?.Guard ?? 0);
            if (gate.Soldiers - keep < Math.Max(8000, enemy.Soldiers / 2)) continue;
            var reply = Counterattack(gate, enemy, keep, 0, true, deadline, guard: guard);
            if (reply is not null && reply.Soldiers >= enemy.Soldiers / 2) yield return reply;
        }
    }

    private IEnumerable<DeployUnitCommand> BreakSieges(bool cross)
    {
        foreach (var enemy in World.Units)
        {
            if (!DeploymentCandidate(enemy) || enemy.EffectiveOrder is not
                { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } ||
                engine.GetSettlement(id) is not { } home || home.OwnerId != Owner || !CanReceive(home) ||
                !cross && !Direct(home) || !Opponent(enemy.OwnerId) ||
                !OrderQuery.IsUnansweredSiege(enemy.Id, id) || Assigned(enemy.Id) >= enemy.Soldiers || Withdrawing(home)) continue;
            // A large garrison is no defense against a unit it cannot hit. Send a field unit to that
            // attacker, not another column into the garrison. Do not strip a second threatened place.
            var choices = new List<(SettlementState Source, long Reserve, int Days, Post? Guard)>();
            foreach (var source in Places)
            {
                if (source.ConfusionDaysRemaining > 0 || source.Soldiers < 16000 ||
                    People(source.Id).Length < 2 || !Local(source.Id, id)) continue;
                if (source.Id != id && (Pressure(source.Id, Advanced).Length > 0 || IsAttackDestination(source.Id) ||
                    !engine.CanStartSettlementWork(source.Id))) continue;
                // The standing convoy target is not a field reserve. A nearby city can send help
                // while retaining half its garrison against its own front.
                long reserve = source.Id == id ? SortieReserve(source, true) : Math.Max(10000L, source.Soldiers / 2);
                var guard = source.Id == id ? null : GuardAt(source, relieving: id, urgent: true);
                reserve = Math.Max(reserve, guard?.Guard ?? 0);
                if (source.Soldiers - reserve < 8000 || AttackFormation(source.Id) is not { } pair ||
                    TravelEstimate(source, home, pair) >= ResponseDays ||
                    RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), Policies()) is not
                        { Days: < ResponseDays, Obstacle: false, HostileBuilding: false } route) continue;
                choices.Add((source, reserve, route.Days, guard));
            }
            foreach (var option in choices.OrderBy(c => c.Days).ThenByDescending(c => c.Source.Soldiers - c.Reserve))
                if (Counterattack(option.Source, enemy, option.Reserve, 0, true, ResponseDays, guard: option.Guard) is { } plan) yield return plan;
        }
    }
}
