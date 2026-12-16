using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class DefensePlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges,
    FormationPlanner formations, DefenseAssignments defenses, EvacuationPlanner evacuation)
{
    internal void Deploy()
    {
        bool cross = AiPermissions.CorpsOptions(forces.World, forces.Companion, forces.Owner).CrossCorpsRelief;
        evacuation.Evacuate();
        var rejectedPlans = new List<DeployUnitCommand>();
        while (orders.More)
        {
            var threatened = forces.Places.Where(s => battlefield.Pressure(s.Id, forces.Advanced).Any(u => forces.Opponent(u.OwnerId)))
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
                    orders.Send(null);
                    if (!orders.More) break;
                    continue;
                }
                if (rejectedPlans.Any(previous => SameDeployment(previous, plan))) continue;
                attempted = true;
                // A free route cell may already be occupied at deployment. Keep the original attack.
                bool sent;
                if (plan.Waypoint is null) sent = orders.Send(plan);
                else if (orders.PrepareDeployments().TryPrepare(plan, out var prepared) == CommandRejection.None)
                    sent = orders.Send(plan, prepared);
                else sent = orders.Send(plan with { Waypoint = null });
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
        first.Positions.Count == second.Positions.Count &&
        first.Positions.All(p => second.Positions.TryGetValue(p.Key, out var position) && position == p.Value);

    private int ThreatScore(UnitState unit, SettlementState home) =>
        forces.Breaching(unit.FormationId) && (home.Durability <= home.MaxDurability / 3 || sieges.Forecast(home).Breach) ? 320 :
        forces.Policy.Formations.FirstOrDefault(p => p.Value == unit.FormationId).Key switch
        {
            AiFormationRole.Mobile => 80,
            AiFormationRole.Crossbow => 160,
            AiFormationRole.MixedRanged => 120,
            AiFormationRole.SiegeTower => 280,
            AiFormationRole.Ram => 200,
            AiFormationRole.Catapult => 240,
            _ => 40
        };

    private static MilitaryOrder Intercept(UnitState target) =>
        new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = target.Id };

    private IEnumerable<DeployUnitCommand?> Interceptions(HashSet<int> threatened, bool defending)
    {
        var builders = defending ? [] : forces.World.Units.Where(u => forces.DeploymentCandidate(u) &&
            u.EffectiveOrder?.Kind == MilitaryOrderKind.Construct && forces.Opponent(u.OwnerId)).ToArray();
        if (!defending && builders.Length == 0) yield break;
        foreach (var source in forces.Places)
        {
            if (threatened.Contains(source.Id) != defending || source.ConfusionDaysRemaining > 0 ||
                source.Soldiers < (defending ? 16000 : 20000) || forces.People(source.Id).Length < 2 || defending && sieges.Withdrawing(source)) continue;
            var enemies = defending ? battlefield.Pressure(source.Id, forces.Advanced) : builders;
            var candidates = new List<(UnitState Unit, int Days, long Covered, int Score, long Focus)>();
            foreach (var enemy in enemies)
            {
                if (!forces.Opponent(enemy.OwnerId)) continue;
                long covered = battlefield.Assigned(enemy.Id);
                int score = defending ? ThreatScore(enemy, source) : 0;
                if (covered >= enemy.Soldiers && score < 200) continue;
                int? days = defending ? navigation.ApproachDays(enemy, source.Id) :
                    formations.AttackFormation(source.Id) is { } pair && CanIntercept(source, enemy, pair) ?
                        navigation.RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), forces.Policies())?.Days + enemy.DepartureDaysRemaining : null;
                if (days is not int eta || eta >= ResponseDays) continue;
                long focus = covered > 0 && score >= 200 && eta < ReinforcementWindow
                    ? FocusSupport(source, enemy, covered) : 0;
                if (covered < enemy.Soldiers || focus > 0) candidates.Add((enemy, eta, covered, score, focus));
            }
            if (candidates.Count == 0) continue;
            var guard = defending ? null : defenses.GuardAt(source);
            long reserve = defending ? sieges.SortieReserve(source, false) : Math.Max(8000, guard?.Guard ?? 0);
            foreach (var candidate in candidates.OrderBy(c => c.Covered > 0 && c.Focus == 0)
                .ThenBy(c => c.Days - c.Score - (c.Focus > 0 ? 30 : 0)))
            {
                bool breach = defending && forces.Breaching(candidate.Unit.FormationId) && sieges.Forecast(source).Breach;
                long keep = breach ? sieges.SortieReserve(source, true) : reserve;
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

    private bool CanIntercept(SettlementState source, UnitState enemy, (int Land, int? Naval) pair)
    {
        var travel = forces.Rules.Travel(pair.Land, pair.Naval);
        return enemy.DepartureDaysRemaining < ResponseDays &&
            travel.OptimisticDays(forces.Rules.SettlementArea(source), new(enemy.Position, forces.Rules.UnitFootprint(enemy))) <
                ResponseDays - enemy.DepartureDaysRemaining;
    }

    private DeployUnitCommand? Counterattack(SettlementState source, UnitState target, long reserve, int wait, bool clear,
        int deadline = int.MaxValue, long focus = 0, Post? guard = null)
    {
        long need = Math.Max(focus, target.Soldiers - battlefield.Assigned(target.Id));
        if (need <= 0 || source.Soldiers - reserve < 8000) return null;
        var people = defenses.AvailableCommanders(source.Id, guard);
        if (people.Length < 2) return null;
        int count = Math.Min(5, people.Length / 2);
        var members = new[] { people[0] }.Concat(people.Skip(1)
            .OrderBy(p => PersonnelRulebook.AffinityDistance(p, people[0])).Take(count - 1)).ToArray();
        long soldiers = Math.Min(source.Soldiers - reserve, Math.Min(25000, forces.Capacity(people[0])));
        soldiers = Math.Min(soldiers, Math.Max(8000, need));
        if (soldiers < 8000) return null;
        var plan = formations.PlanSortie(source, members, (uint)soldiers, Intercept(target), null, target, true, false, wait,
            forces.Corps.Treasury.Money);
        if (plan is null || plan.Route.Days >= deadline || clear && (plan.Route.Obstacle || plan.Route.HostileBuilding)) return null;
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
                forces.GetSettlement(region) is not { Soldiers: >= 20000, ConfusionDaysRemaining: 0, Morale: > 0 } gate ||
                !forces.Direct(gate) || !forces.Fortified(gate) || !CanReceive(gate) || forces.People(region).Length < 2 ||
                battlefield.IsAttackDestination(region) || battlefield.Assigned(enemy.Id) > 0 ||
                navigation.ApproachDays(enemy, target) is not int deadline || deadline <= 1) continue;
            long keep = Math.Max(battlefield.Reserve(gate), sieges.SortieReserve(gate, false));
            var guard = defenses.GuardAt(gate, relieving: target);
            keep = Math.Max(keep, guard?.Guard ?? 0);
            if (gate.Soldiers - keep < Math.Max(8000, enemy.Soldiers / 2)) continue;
            var reply = Counterattack(gate, enemy, keep, 0, true, deadline, guard: guard);
            if (reply is not null && reply.Soldiers >= enemy.Soldiers / 2) yield return reply;
        }
    }

    private IEnumerable<DeployUnitCommand> BreakSieges(bool cross)
    {
        foreach (var enemy in forces.World.Units)
        {
            if (!forces.DeploymentCandidate(enemy) || enemy.EffectiveOrder is not
                { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } ||
                forces.GetSettlement(id) is not { } home || home.OwnerId != forces.Owner || !CanReceive(home) ||
                !cross && !forces.Direct(home) || !forces.Opponent(enemy.OwnerId) ||
                !navigation.OrderQuery.IsUnansweredSiege(enemy.Id, id) ||
                battlefield.Assigned(enemy.Id) >= enemy.Soldiers || sieges.Withdrawing(home)) continue;
            // A large garrison is no defense against a unit it cannot hit. Send a field unit to that
            // attacker, not another column into the garrison. Do not strip a second threatened place.
            var choices = new List<(SettlementState Source, long Reserve, int Days, Post? Guard)>();
            foreach (var source in forces.Places)
            {
                if (source.ConfusionDaysRemaining > 0 || source.Soldiers < 16000 ||
                    forces.People(source.Id).Length < 2) continue;
                if (source.Id != id && (battlefield.Pressure(source.Id, forces.Advanced).Length > 0 || battlefield.IsAttackDestination(source.Id) ||
                    !forces.CanStartSettlementWork(source.Id))) continue;
                // The standing convoy target is not a field reserve. A nearby city can send help
                // while retaining half its garrison against its own front.
                long reserve = source.Id == id ? sieges.SortieReserve(source, true) : Math.Max(10000L, source.Soldiers / 2);
                var guard = source.Id == id ? null : defenses.GuardAt(source, relieving: id, urgent: true);
                reserve = Math.Max(reserve, guard?.Guard ?? 0);
                if (source.Soldiers - reserve < 8000 || formations.AttackFormation(source.Id) is not { } pair ||
                    !CanIntercept(source, enemy, pair) ||
                    navigation.RouteFrom(source, pair.Land, pair.Naval, Intercept(enemy), forces.Policies()) is not
                        { Days: < ResponseDays, Obstacle: false, HostileBuilding: false } route) continue;
                choices.Add((source, reserve, route.Days, guard));
            }
            foreach (var option in choices.OrderBy(c => c.Days).ThenByDescending(c => c.Source.Soldiers - c.Reserve))
                if (Counterattack(option.Source, enemy, option.Reserve, 0, true, ResponseDays, guard: option.Guard) is { } plan) yield return plan;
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
        {
            var order = new MilitaryOrder(MilitaryOrderKind.Return, null, need.Place.Id);
            int deadline = need.Urgent ? sieges.Forecast(need.Place).ReliefDeadline : ResponseDays;
            var options = new List<(SettlementState Place, OfficerState Leader, uint Amount, int Days, bool Emergency, long Cost)>();
            foreach (var source in forces.Places)
            {
                if (source.Id == need.Place.Id || source.ConfusionDaysRemaining > 0 || source.Soldiers <= 1000 ||
                    forces.People(source.Id).Length == 0) continue;
                var incoming = battlefield.Pressure(source.Id, forces.Advanced);
                if (incoming.Length > 0 && sieges.Withdrawing(source)) continue;
                bool fortified = forces.Fortified(source);
                long usable = source.Soldiers - Math.Max(fortified ? 10000 : 0, battlefield.Holdings.Homes[source.Id].Threat);
                var guard = defenses.GuardAt(source, relieving: need.Place.Id, urgent: need.Urgent);
                usable -= guard?.Protected ?? 0;
                bool emergency = usable <= 0;
                if (emergency)
                {
                    // Only an unthreatened pass guarding a city can release its last reserve. Prefer
                    // normal reinforcements and leave the remainder at the pass if the gap is small.
                    if (!fortified || source.Kind == SettlementKind.City || !need.Urgent ||
                        need.Place.Kind != SettlementKind.City || incoming.Length != 0 || battlefield.IsAttackDestination(source.Id) ||
                        !forces.CanStartSettlementWork(source.Id) ||
                        forces.City(source.Id) != forces.City(need.Place.Id) && !forces.Geography.Borders(source.Id, need.Place.Id)) continue;
                    usable = Math.Min(source.Soldiers, need.Shortage);
                }
                var officers = defenses.AvailableCommanders(source.Id, guard);
                if (officers.Length == 0 || guard?.CommanderId is not null && officers.Length < 2) continue;
                var leader = officers[0];
                long maximum = fortified ? Math.Min(10000, forces.Capacity(leader)) : forces.Capacity(leader);
                uint amount = (uint)Math.Min(Math.Min(usable, maximum), need.Space);
                if (amount == 0 || formations.Basic([leader], true) is not { } pair ||
                    defenses.ReliefRoute(source, need.Place, leader, pair, amount, deadline) is not { } arrival) continue;
                long cost = arrival.Days + (amount - arrival.Delivered) * deadline / amount;
                options.Add((source, leader, amount, arrival.Days, emergency, cost));
            }
            foreach (var option in options.OrderBy(o => o.Emergency)
                .ThenByDescending(o => battlefield.Holdings.Homes[o.Place.Id].Defends == need.Place.Id).ThenBy(o => o.Cost).ThenBy(o => o.Days)
                .ThenByDescending(o => o.Amount))
            {
                var plan = formations.PlanSortie(option.Place, [option.Leader], option.Amount, order, need.Place, null, true, true, 0,
                    forces.Corps.Treasury.Money);
                if (plan is { Route: { Obstacle: false, HostileBuilding: false } } && plan.Route.Days <= deadline &&
                    risks.ReturnRisk(option.Place, plan)?.Delivery(plan.Command.Soldiers) != 0)
                    yield return plan.Command;
            }
        }
    }

    // Only consider a second group for a dangerous machine. Compare ordinary damage instead
    // of treating the number of troops already assigned as a promise to defeat the target.
    private long FocusSupport(SettlementState home, UnitState enemy, long covered)
    {
        if (covered >= enemy.Soldiers * 2L || forces.Rules.CombatFormation(enemy) is not { } defense) return 0;
        UnitState? first = null;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !Active(unit) ||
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
        long extra = Math.Min(Math.Min(25000, forces.Capacity(commander)), home.Soldiers - sieges.SortieReserve(home, false));
        if (extra < 8000) return 0;
        extra = Math.Min(extra, Math.Max(8000, enemy.Soldiers));
        long support = CombatMath.TroopDamage(new((uint)extra, home.Morale, forces.Ability(commander).Leadership, 1, 10),
            victim, formation, defense, false, 0);
        // Finish in time or at least halve the estimated time under fire.
        if (support == 0 || support < damage && (damage + support) * deadline < enemy.Soldiers) return 0;
        return extra;
    }

    private DeployUnitCommand ForwardIntercept(SettlementState home, UnitState enemy, DeployUnitCommand command)
    {
        if (enemy.ActiveWaypoint is not null ||
            enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
            order.SettlementId != home.Id || navigation.RouteTo(enemy, order, enemy.Id) is not { Days: >= 5, CellCount: >= 5 } path ||
            sieges.FirstFireDays(home, enemy, path.Days + enemy.DepartureDaysRemaining) < 5) return command;
        var travel = forces.Rules.Travel(command.FormationId, command.NavalFormationId, command.Soldiers);
        var origin = forces.Rules.SettlementArea(home);
        var map = forces.Content.Military!;
        WorldPosition? best = null;
        int bestScore = int.MinValue, deadline = 0;
        // Sample the incoming route on our side of the front. Prefer an approach to slow
        // terrain or a narrow pass. Only the winner needs an actual route from the garrison.
        for (int i = path.CellCount / 3; i < path.CellCount - 1; i += Math.Max(1, path.CellCount / 8))
        {
            var cell = path.Cells[i];
            var point = MapCoordinates.Center(cell);
            if (forces.Geography.BuildingAt(cell) is not null || forces.Rules.Map.IsWater(point) ||
                forces.Rules.RegionAt(point) is not int region || forces.GetSettlement(region)?.OwnerId != forces.Owner ||
                travel.Map.PassageCost(point, travel.Shape, travel.Mode, []) is null) continue;
            int arrival = enemy.DepartureDaysRemaining + path.Days * i / path.CellCount;
            int lead = arrival - travel.OptimisticDays(origin, travel.AreaAt(point));
            if (lead < 0 || origin.IntersectsExpanded(travel.AreaAt(point), MapCoordinates.UnitsPerCell)) continue;
            int score = -Math.Abs(lead - 1);
            var ahead = path.Cells[i - 1];
            if (forces.Policy.SlowTerrainIds.Contains(map.TerrainIds[ahead.Y * map.Width + ahead.X])) score += 3;
            if (forces.Policy.SlowTerrainIds.Contains(map.TerrainIds[cell.Y * map.Width + cell.X])) score -= 3;
            int dx = Math.Sign(cell.Y - ahead.Y), dy = Math.Sign(ahead.X - cell.X);
            if (Blocked(cell.X + dx, cell.Y + dy) || Blocked(cell.X - dx, cell.Y - dy)) score += 2;
            if (score <= bestScore) continue;
            best = point;
            bestScore = score;
            deadline = arrival;
        }
        if (best is not { } via || navigation.RouteFrom(home, command.FormationId, command.NavalFormationId,
            new(MilitaryOrderKind.Move, via, null), command.Policies, command.Soldiers) is not
            { Obstacle: false, HostileBuilding: false, Water: false } route || route.Days > deadline) return command;
        return command with { Waypoint = via, DepartureDelayDays = Math.Min(command.DepartureDelayDays, deadline - route.Days) };

        bool Blocked(int x, int y) => x < 0 || y < 0 || x >= map.Width || y >= map.Height ||
            travel.Map.PassageCost(MapCoordinates.Center(new(x, y)), travel.Shape, travel.Mode, []) is null;
    }
}
