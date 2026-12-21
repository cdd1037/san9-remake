using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class DefensePlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, SiegeAssessment sieges,
    FormationPlanner formations, DefenseAssignments defenses, EvacuationPlanner evacuation)
{
    internal void Deploy()
    {
        bool cross = AiPermissions.CorpsOptions(forces.World, forces.Companion, forces.Owner).CrossCorpsRelief;
        evacuation.Evacuate();
        var rejectedPlans = new List<DeployUnitCommand>();
        while (orders.More)
        {
            var threatened = forces.Places.Where(s => battlefield.Pressure(s.Id).Any(u => forces.Opponent(u.OwnerId)))
                .Select(s => s.Id).ToHashSet();
            var plans = Defend(cross)
                .Concat(InterceptBuilders(threatened))
                .Concat(Reinforcements(cross))
                .Concat(InterceptPassingArmies(threatened));
            bool submitted = false;
            foreach (var plan in plans)
            {
                if (plan is null)
                {
                    orders.Send(null);
                    if (!orders.More) break;
                    continue;
                }
                if (rejectedPlans.Any(previous => SameDeployment(previous, plan))) continue;
                if (orders.Send(plan))
                {
                    submitted = true;
                    rejectedPlans.Clear();
                    break; // Only an accepted order changes officer availability and coverage.
                }
                if (!orders.More) return;
                rejectedPlans.Add(plan);
            }
            if (!submitted) break;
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
        first.Positions.Count == second.Positions.Count &&
        first.Positions.All(p => second.Positions.TryGetValue(p.Key, out var position) && position == p.Value);

    private readonly record struct Threat(UnitState Enemy, int Days, long Covered, long Loss, long Breach,
        int Wait, long Reserve, long Focus)
    {
        internal long Need => Math.Max(Focus, Enemy.Soldiers - Covered);
    }

    private IEnumerable<DeployUnitCommand?> Defend(bool cross)
    {
        var relief = new List<(SettlementState Home, Threat Target, int Before)>();
        foreach (var home in forces.World.Settlements)
        {
            if (home.OwnerId != forces.Owner || !CanReceive(home)) continue;
            bool local = forces.Direct(home);
            if (!local && !cross) continue;
            var attackers = battlefield.Pressure(home.Id);
            if (attackers.Length == 0 || sieges.Withdrawing(home)) continue;
            var people = local && home.ConfusionDaysRemaining == 0 ? forces.CommandersAt(home.Id) : [];
            var candidates = new List<Threat>();
            int? reliefDeadline = null;
            var risk = sieges.Forecast(home);
            foreach (var enemy in attackers)
            {
                if (!forces.Opponent(enemy.OwnerId)) continue;
                bool unanswered = enemy.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order &&
                    order.SettlementId == home.Id && navigation.OrderQuery.IsUnansweredSiege(enemy.Id, home.Id);
                if (!unanswered && people.Length < 2) continue;
                int? arrival = unanswered ? 0 : navigation.ApproachDays(enemy, home.Id);
                if (arrival is not int days || days >= ResponseDays) continue;
                int deadline = unanswered ? reliefDeadline ??= ReliefDeadline(home, risk) : ResponseDays;
                long covered = battlefield.Assigned(enemy.Id, deadline);
                var fire = sieges.Threat(home, enemy, days);
                int formation = navigation.AssaultFormation(enemy, home.Id).Id;
                bool siege = forces.IsSiege(formation);
                long breach = forces.Breaching(formation) ? fire.Breach(risk) : 0;
                long reserve = sieges.SortieReserve(home, unanswered || breach > 0);
                long focus = people.Length >= 2 && covered > 0 && siege &&
                    fire.Fire < ReinforcementWindow ? FocusSupport(home, enemy, covered, reserve) : 0;
                int wait = unanswered || siege
                    ? 0 : Math.Max(0, days - ReinforcementWindow);
                var threat = new Threat(enemy, days, covered, fire.Loss(risk), breach, wait, reserve, focus);
                if (unanswered && covered < enemy.Soldiers) relief.Add((home, threat, deadline + 1));
                if (people.Length >= 2 && InterceptionSize(home, home.Soldiers - reserve,
                    forces.Capacity(people[0]), threat.Need) > 0) candidates.Add(threat);
            }
            foreach (var target in candidates.OrderBy(t => t.Covered > 0 && t.Focus == 0)
                .ThenByDescending(t => t.Breach).ThenByDescending(t => t.Loss)
                .ThenBy(t => t.Days).ThenByDescending(t => t.Need).ThenBy(t => t.Enemy.Id))
                yield return Counterattack(home, people, target.Enemy, target.Reserve, target.Wait, int.MaxValue,
                    target.Need, candidates.Count - 1);
        }

        // Only a gap left after local interception can call another post into the field.
        foreach (var (home, target, before) in relief.OrderByDescending(r => r.Target.Loss))
            foreach (var plan in Relieve(home, target, before))
                yield return plan;
    }

    private int ReliefDeadline(SettlementState home, SiegeForecast risk)
    {
        var supported = sieges.WithReturns(home, risk);
        return supported.FallDays <= ReinforcementWindow ? supported.ReliefDeadline : ResponseDays - 1;
    }

    private IEnumerable<DeployUnitCommand> Relieve(SettlementState home, Threat target, int before)
    {
        var choices = new List<(SettlementState Source, OfficerState[] People, long Reserve, int Days)>();
        foreach (var source in forces.Places)
        {
            if (source.Id == home.Id || source.ConfusionDaysRemaining > 0 || forces.People(source.Id).Length < 2 ||
                battlefield.Pressure(source.Id).Length > 0 || battlefield.IsAttackDestination(source.Id) ||
                !forces.CanStartSettlementWork(source.Id)) continue;
            var guard = defenses.GuardAt(source, relieving: home.Id, urgent: true);
            long reserve = guard?.Hold() ?? battlefield.Holdings.Homes[source.Id].LocalGuard;
            var people = defenses.AvailableCommanders(source.Id, guard);
            if (people.Length < 2 || InterceptionSize(source, source.Soldiers - reserve,
                forces.Capacity(people[0]), target.Need) == 0 ||
                InterceptionRoute(source, people, target.Enemy, 0) is not { Days: < ResponseDays } route) continue;
            choices.Add((source, people, reserve, route.Days));
        }
        // Survey time orders the sources. Check the deadline and obstacles on the final formation's route.
        foreach (var option in choices.OrderBy(c => c.Days).ThenByDescending(c => c.Source.Soldiers - c.Reserve))
            if (Counterattack(option.Source, option.People, target.Enemy, option.Reserve, 0, before, target.Need)
                is { } plan) yield return plan;
    }

    private IEnumerable<DeployUnitCommand?> InterceptBuilders(HashSet<int> threatened)
    {
        var builders = forces.World.Units.Where(u => forces.DeploymentCandidate(u) &&
            u.EffectiveOrder?.Kind == MilitaryOrderKind.Construct && forces.Opponent(u.OwnerId)).ToArray();
        if (builders.Length == 0) yield break;
        foreach (var source in forces.Places)
        {
            if (threatened.Contains(source.Id) || source.ConfusionDaysRemaining > 0 || forces.People(source.Id).Length < 2) continue;
            var guard = defenses.GuardAt(source);
            long reserve = guard?.Hold() ?? battlefield.Holdings.Homes[source.Id].LocalGuard;
            var people = defenses.AvailableCommanders(source.Id, guard);
            if (people.Length < 2) continue;
            var candidates = new List<(UnitState Enemy, long Covered, int Days)>();
            foreach (var enemy in builders)
            {
                long covered = battlefield.Assigned(enemy.Id);
                if (InterceptionSize(source, source.Soldiers - reserve, forces.Capacity(people[0]), enemy.Soldiers - covered) == 0 ||
                    InterceptionRoute(source, people, enemy, enemy.DepartureDaysRemaining) is not { } route) continue;
                int days = route.Days + enemy.DepartureDaysRemaining;
                if (days < ResponseDays) candidates.Add((enemy, covered, days));
            }
            foreach (var (enemy, covered, _) in candidates.OrderBy(c => c.Covered > 0).ThenBy(c => c.Days))
                yield return Counterattack(source, people, enemy, reserve, enemy.DepartureDaysRemaining,
                    ResponseDays, enemy.Soldiers - covered, candidates.Count - 1);
        }
    }

    private Route? InterceptionRoute(SettlementState source, OfficerState[] people, UnitState enemy, int wait)
    {
        if (wait >= ResponseDays || formations.Survey(people, forces.Corps.Treasury.Money) is not { } pair) return null;
        var travel = forces.Rules.Travel(pair.Land, pair.Naval);
        if (travel.OptimisticDays(forces.Rules.SettlementArea(source),
            new(enemy.Position, forces.Rules.UnitFootprint(enemy))) >= ResponseDays - wait) return null;
        return navigation.RouteFrom(source, pair.Land, pair.Naval, InterceptOrder(enemy), forces.CombatPolicies);
    }

    private DeployUnitCommand? Counterattack(SettlementState source, OfficerState[] people, UnitState target,
        long reserve, int wait, int before, long need, int otherTargets = 0)
    {
        if (people.Length < 2) return null;
        long available = source.Soldiers - reserve;
        uint soldiers = InterceptionSize(source, available, forces.Capacity(people[0]), need);
        if (soldiers == 0) return null;
        uint minimum = MinimumInterception(source, need);
        long spare = (available - soldiers) / minimum;
        long followUp = otherTargets + (need - 1) / soldiers;
        int later = (int)Math.Min(Math.Min(spare, followUp), Math.Min(people.Length - 2, orders.Remaining - 1));
        var plan = formations.Intercept(source, people, soldiers, target, wait, before, later, minimum);
        if (plan is null || target.EffectiveOrder?.Kind != MilitaryOrderKind.Construct &&
            (plan.Route.Obstacle || plan.Route.HostileBuilding)) return null;
        return plan.Command;
    }

    // When the target's immediate defense is covered, a fortress on the enemy
    // approach may intercept instead of waiting for an attack on itself.
    private IEnumerable<DeployUnitCommand> InterceptPassingArmies(HashSet<int> threatened)
    {
        if (forces.Force.IsBarbarian || threatened.Count == 0) yield break;
        foreach (var enemy in forces.World.Units)
        {
            if (!Departed(enemy) || enemy.DepartureDaysRemaining > 0 || enemy.ContactTarget is not null ||
                enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } ||
                !threatened.Contains(target) || !forces.Opponent(enemy.OwnerId) ||
                forces.Rules.RegionAt(enemy.Position) is not int region || region == target || threatened.Contains(region) ||
                forces.GetSettlement(region) is not { Soldiers: > 0, ConfusionDaysRemaining: 0, Morale: > 0 } gate ||
                !forces.Direct(gate) || !forces.Fortified(gate) || !CanReceive(gate) || forces.People(region).Length < 2 ||
                battlefield.IsAttackDestination(region) || battlefield.Assigned(enemy.Id) > 0 ||
                navigation.ApproachDays(enemy, target) is not int deadline || deadline <= 1) continue;
            long keep = sieges.SortieReserve(gate, false);
            var guard = defenses.GuardAt(gate, relieving: target);
            keep = Math.Max(keep, guard?.Hold() ?? battlefield.Holdings.Homes[gate.Id].LocalGuard);
            if (gate.Soldiers - keep < Math.Max(MinimumInterception(gate, enemy.Soldiers), enemy.Soldiers / 2)) continue;
            var reply = Counterattack(gate, defenses.AvailableCommanders(gate.Id, guard), enemy, keep, 0, deadline, enemy.Soldiers);
            if (reply is not null && reply.Soldiers >= enemy.Soldiers / 2) yield return reply;
        }
    }

    private IEnumerable<DeployUnitCommand> Reinforcements(bool cross)
    {
        if (!forces.Places.Any(s => s.ConfusionDaysRemaining == 0 && s.Soldiers > 1000 && forces.People(s.Id).Length != 0))
            yield break;
        defenses.ReviewDefense();
        var priorities = forces.World.Settlements.Where(s => s.OwnerId == forces.Owner && (cross || forces.Direct(s)) &&
                CanReceive(s) && s.ConfusionDaysRemaining == 0)
            .Select(defenses.NeedAt).OfType<ReliefNeed>().Where(t => t.Space > 0).OrderByDescending(t => t.Urgent)
            .ThenByDescending(t => t.Place.Kind == SettlementKind.City)
            .ThenByDescending(t => defenses.Priorities.Count > 0 && t.Place.Id == defenses.Priorities[0].PlaceId).ThenByDescending(t => t.Shortage);
        foreach (var need in priorities)
            foreach (var option in defenses.Reinforcements(need))
                yield return formations.ReturnCommand(option.March);
    }

    // Only consider a second group for a dangerous machine. Compare ordinary damage instead
    // of treating the number of troops already assigned as a promise to defeat the target.
    private long FocusSupport(SettlementState home, UnitState enemy, long covered, long reserve)
    {
        if (covered >= enemy.Soldiers * 2L || forces.Rules.CombatFormation(enemy) is not { } defense) return 0;
        UnitState? first = null;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !CanContribute(unit) ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } || id != enemy.Id) continue;
            if (first is not null) return 0;
            first = unit;
        }
        if (first is null || forces.Rules.CombatFormation(first) is not { } formation ||
            forces.CommandersAt(home.Id).FirstOrDefault() is not { } commander) return 0;
        var victim = sieges.FieldStrength(enemy);
        long damage = CombatMath.TroopDamage(sieges.FieldStrength(first), victim, formation, defense, false, 0);
        int deadline = Math.Min(ReinforcementWindow, sieges.Forecast(home).FallDays);
        if (damage * deadline >= enemy.Soldiers) return 0;
        uint extra = InterceptionSize(home, home.Soldiers - reserve, forces.Capacity(commander), enemy.Soldiers);
        if (extra == 0) return 0;
        long support = CombatMath.TroopDamage(new(extra, home.Morale, forces.Ability(commander).Leadership, 1, 10),
            victim, formation, defense, false, 0);
        // Finish in time or at least halve the estimated time under fire.
        if (support == 0 || support < damage && (damage + support) * deadline < enemy.Soldiers) return 0;
        return extra;
    }
}
