using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // A successful evacuation is an ordinary return order. Other corps must not refill the
    // abandoned post in the same planning phase, including after a continuation.
    private bool Withdrawing(SettlementState home) =>
        Pressure(home.Id, Advanced).Length > 0 &&
        World.Units.Any(u => u.OwnerId == Owner && u.ServicePlaceId == home.Id && !u.HasEnteredDailyCycle &&
            u.Order is { Kind: MilitaryOrderKind.Return, SettlementId: int to } && to != home.Id) &&
        (home.Soldiers == 0 || Forecast(home).FallDays <= ReinforcementWindow);

    private void Evacuate()
    {
        if (Force.IsBarbarian) return;
        foreach (var home in Places)
        {
            if (!More) break;
            if (home.Soldiers == 0 || home.ConfusionDaysRemaining > 0 || Pressure(home.Id, Advanced).Length == 0 ||
                People(home.Id).Length == 0 || Withdrawing(home)) continue;
            var risk = Forecast(home);
            if (risk.FallDays > ReinforcementWindow || risk.Incoming == 0) continue;
            bool hasCity = World.Settlements.Any(s => s.OwnerId == Owner && s.Id != home.Id &&
                s.Kind == SettlementKind.City && CanReceive(s) && !Withdrawing(s));
            if (home.Kind == SettlementKind.City && !hasCity) continue;
            if (CanHold(home, risk) || HasRescue(home, ref risk)) continue;
            WithdrawGarrison(home, risk, hasCity);
        }
    }

    private bool CanHold(SettlementState home, SiegeForecast risk)
    {
        var attackers = Pressure(home.Id, Advanced);
        var area = rules.SettlementArea(home);
        // Fire alone cannot occupy an empty post. A ranged siege formation can stop short of it.
        if (!attackers.Any(u => u.DepartureDaysRemaining < ReinforcementWindow &&
            (new MapOccupancy(u.Position, rules.UnitFootprint(u)).IntersectsExpanded(area, MapCoordinates.UnitsPerCell) ||
             rules.Formation(u).Attack is { RangedSiege: false, RequiresWaterContact: false } &&
             ApproachDays(u, home.Id) <= ReinforcementWindow))) return true;

        if (home.Soldiers >= 16000 && People(home.Id).Length >= 2)
        {
            long available = home.Soldiers - SortieReserve(home, true);
            if (risk.Breach && risk.WallDays > 1 && available >= 8000 &&
                attackers.Any(u => Breaching(u.FormationId))) return true;
            if (!risk.Breach && available >= Math.Max(8000, risk.Incoming) &&
                attackers.Any(u => OrderQuery.IsUnansweredSiege(u.Id, home.Id))) return true;
        }

        // Count only exchanges possible before the predicted loss. Do not sell days at a flat price.
        if (risk.FallDays <= 1 || rules.Place(home).Combat is not { } defense) return false;
        var reply = rules.FacilityAttack(home);
        if (reply.Attack is null) return false;
        var garrison = new CombatStrength(home.Soldiers, home.Morale, GarrisonLeadership(home.Id), 1, 10);
        foreach (var enemy in attackers)
        {
            int days = risk.FallDays - 1 - enemy.DepartureDaysRemaining;
            if (days <= 0 || rules.CombatFormation(enemy) is not { } formation) continue;
            var body = new MapOccupancy(enemy.Position, rules.UnitFootprint(enemy));
            int range = rules.AttackRange(reply.Attack, area, body, false);
            if (range <= 0 || !area.IntersectsExpanded(body, range)) continue;
            long losses = (long)days * CombatMath.TroopDamage(garrison, FieldStrength(enemy), defense, formation,
                false, 0, reply.UsesRockfallPower);
            if (Math.Min(losses, enemy.Soldiers) >= home.Soldiers ||
                attackers.Length == 1 && losses >= enemy.Soldiers) return true;
        }
        return false;
    }

    private void WithdrawGarrison(SettlementState home, SiegeForecast risk, bool hasCity)
    {
        if (!Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int marchId) ||
            !rules.Formations.TryGetValue(marchId, out var march)) return;
        var targets = Places.Where(s => s.Id != home.Id && s.ConfusionDaysRemaining == 0 &&
                Local(home.Id, s.Id) && Pressure(s.Id, Advanced).Length == 0 && !IsAttackDestination(s.Id) && FreeCapacity(s) > 0)
            .OrderByDescending(s => s.Kind == SettlementKind.City)
            .ThenBy(s => rules.SettlementArea(s).DistanceTo(rules.SettlementArea(home))).Take(2).ToArray();
        if (targets.Length == 0) return;
        int seats = Math.Min(5, march.OfficerCapacity);
        uint capacity = march.SoldierCapacity;
        long cost = march.DeploymentCost;
        if (rules.BasicNavalFormationId is int navy)
        {
            var ship = rules.Formations[navy];
            seats = Math.Min(seats, ship.OfficerCapacity);
            capacity = Math.Min(capacity, ship.SoldierCapacity);
            cost += ship.DeploymentCost;
        }
        var commanders = CommandersAt(home.Id);
        var ranked = commanders.Length > seats ? EvacuationPriority(home, risk, commanders, hasCity) : commanders;
        while (More && home.Soldiers > 0)
        {
            var people = CommandersAt(home.Id);
            if (people.Length == 0) break;
            int maxTeams = Math.Min(people.Length, limit - attempts);
            if (cost > 0) maxTeams = (int)Math.Min(maxTeams, Corps.Treasury.Money / cost);
            if (maxTeams <= 0) break;
            // Exclude unsafe or full destinations before reserving officers for a second team.
            var receivers = targets.Select(target => (Target: target, Space: FreeCapacity(target),
                    Order: new MilitaryOrder(MilitaryOrderKind.Return, null, target.Id)))
                .Where(t => t.Space > 0 && Safe(RouteFrom(home, marchId, rules.BasicNavalFormationId, t.Order, Policies(true))))
                .ToArray();
            long total = Math.Min(home.Soldiers, receivers.Sum(t => t.Space));
            if (total == 0) break;
            Sortie? best = null;
            long bestArrival = 0;
            foreach (var (target, space, order) in receivers)
            {
                var (members, soldiers) = WithdrawalTeam(total, space, people, ranked, seats, capacity, maxTeams);
                var plan = PlanSortie(home, members, soldiers, order, target, null, true, true, 0, Corps.Treasury.Money);
                if (plan is null || !Safe(plan.Route)) continue;
                long arrival = ReturnRisk(home, plan)?.Delivery(plan.Command.Soldiers) ?? plan.Command.Soldiers;
                if (arrival == 0) continue;
                if (best is null || arrival > bestArrival || arrival == bestArrival && plan.Route.Days < best.Route.Days)
                {
                    bestArrival = arrival;
                    best = plan;
                }
            }
            if (best is null || !Send(best.Command)) break;
            home = engine.GetSettlement(home.Id)!;
        }

        static bool Safe(Route? route) => route is { Days: <= ResponseDays, Obstacle: false,
            HostileBuilding: false, HostileRegion: false };
    }

    private (OfficerState[] Members, uint Soldiers) WithdrawalTeam(long troops, long space, OfficerState[] commanders,
        OfficerState[] ranked, int seats, uint troopLimit, int maxTeams)
    {
        // Reserve commanders for subsequent teams before assigning deputies. Distribute troops
        // across the required teams so an extra five officers do not leave with a single soldier.
        maxTeams = (int)Math.Min(troops, maxTeams);
        int required = (commanders.Length + seats - 1) / seats;
        if (space < troops) required = Math.Max(required, 2);
        int teams = 0;
        long capacity = 0;
        while (teams < maxTeams && (teams < required || capacity < troops))
            capacity += Math.Min(Capacity(commanders[teams++]), troopLimit);
        var leader = commanders[0];
        long first = Math.Min(Capacity(leader), troopLimit);
        long share = space < troops ? space : (troops + teams - 1) / teams;
        long amount = Math.Min(first, Math.Min(space, Math.Max(share, troops - (capacity - first))));
        amount = Math.Min(amount, troops - teams + 1);
        var deputies = commanders.Skip(teams).Select(p => p.Id).ToHashSet();
        return ([leader, .. ranked.Where(p => deputies.Contains(p.Id)).Take(seats - 1)], (uint)amount);
    }

    private OfficerState[] EvacuationPriority(SettlementState home, SiegeForecast risk,
        OfficerState[] people, bool hasCity)
    {
        // Capture participants belong to the winning force. Do not combine rival armies.
        var groups = new Dictionary<int, (int Count, bool Doubles)>();
        var area = rules.SettlementArea(home);
        foreach (var enemy in Pressure(home.Id, Advanced))
        {
            if (World.Forces.Any(f => f.Id == enemy.OwnerId && f.IsBarbarian)) continue;
            if (enemy.DepartureDaysRemaining >= risk.FallDays || ApproachDays(enemy, home.Id) is not int eta ||
                FirstFireDays(home, enemy, eta) >= risk.FallDays) continue;
            // Even distant fire may cause a loss with no city to escape to.
            groups.TryAdd(enemy.OwnerId, default);
            var formation = rules.Formation(enemy);
            bool close = new MapOccupancy(enemy.Position, rules.UnitFootprint(enemy))
                .IntersectsExpanded(area, MapCoordinates.UnitsPerCell);
            if (!close && (formation.Attack?.RangedSiege == true || eta > risk.FallDays)) continue;
            var group = groups.GetValueOrDefault(enemy.OwnerId);
            groups[enemy.OwnerId] = (group.Count + 1, group.Doubles || formation.DoublesCapture);
        }
        int Risk(OfficerState person)
        {
            var a = Ability(person);
            int highest = Math.Max(Math.Max(a.Leadership, a.War), Math.Max(a.Intelligence, a.Politics));
            bool mount = World.Treasures.Any(t => t.HolderId == person.Id && Treasures.Items[t.Id].EscapeMount);
            int chance = 0;
            foreach (var group in groups.Values)
                chance = Math.Max(chance, BattleCaptureRules.Chance(engine.Companion.UseHighestAbilityForCapture ? highest : a.War,
                    group.Count, BattleRank.Middle, hasCity, mount, group.Doubles, engine.Companion.NoRetreatCaptureBonus));
            int worth = person.Status == OfficerStatus.Ruler ? 12000 :
                person.Status == OfficerStatus.Governor || highest >= 90 ? 6000 : 3000;
            return chance * worth / 100;
        }
        // Stable ties preserve the normal commander order.
        return people.Select(p => (Person: p, Value: Risk(p)))
            .OrderByDescending(p => p.Person.Status == OfficerStatus.Ruler)
            .ThenByDescending(p => p.Value).Select(p => p.Person).ToArray();
    }

    private bool HasRescue(SettlementState home, ref SiegeForecast risk)
    {
        Span<long> arrivals = stackalloc long[ReinforcementWindow];
        arrivals.Clear();
        Dictionary<int, long>? intercepted = null;
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != Owner || !Active(unit) || unit.EffectiveOrder is not { } order) continue;
            if (ReturningTo(unit, home.Id))
            {
                int? eta = unit.ActiveWaypoint is null ? UnitTo(unit, home.Id)?.Days + unit.DepartureDaysRemaining
                    : WaypointArrival(unit);
                if (eta is not int days || days > ReinforcementWindow || unit.Soldiers == 0) continue;
                arrivals[Math.Max(1, days) - 1] += unit.Soldiers;
                continue;
            }
            if (order is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int target } ||
                engine.GetUnit(target) is not { } enemy || ProjectedOrder(enemy)?.SettlementId != home.Id ||
                !ArrivesWithin(unit, order, risk.FallDays)) continue;
            intercepted ??= [];
            intercepted[target] = intercepted.GetValueOrDefault(target) + unit.Soldiers;
        }
        // Keep the cached forecast untouched. Only count relief if the post still stands on arrival.
        long[]? adjusted = null;
        for (int day = 0; day < risk.ReliefDeadline; day++)
        {
            if (arrivals[day] == 0) continue;
            adjusted ??= (long[])risk.Losses!.Clone();
            for (int i = day; i < adjusted.Length; i++) adjusted[i] -= arrivals[day];
            var supported = risk with { Losses = adjusted };
            int fall = supported.DaysHolding(home.Soldiers);
            if (fall > ReinforcementWindow) return true;
            risk = supported with { TroopDays = fall };
        }
        if (intercepted is not null)
        {
            long covered = 0, threat = 0;
            foreach (var attacker in Pressure(home.Id, Advanced))
            {
                if (risk.Breach && !Breaching(attacker.FormationId) ||
                    ApproachDays(attacker, home.Id) is not int eta ||
                    FirstFireDays(home, attacker, eta) >= risk.FallDays) continue;
                threat += attacker.Soldiers;
                covered += Math.Min(intercepted.GetValueOrDefault(attacker.Id), attacker.Soldiers);
            }
            if (threat > 0 && covered >= threat) return true;
        }
        if (risk.WallDays <= ReinforcementWindow || !Fortified(home) || risk.Incoming <= home.Soldiers) return false;
        long needed = risk.Losses!.Max() + 1 - home.Soldiers;
        if (needed > 10000 || FreeCapacity(home) < needed) return false;
        foreach (var source in Places)
        {
            if (source.Id == home.Id || source.ConfusionDaysRemaining > 0 || source.Soldiers < 10000L + needed ||
                Pressure(source.Id, Advanced).Length > 0 || !Local(source.Id, home.Id) ||
                CommandersAt(source.Id).FirstOrDefault() is not { } leader ||
                Capacity(leader) < needed ||
                Basic([leader], true) is not { } pair || TravelEstimate(source, home, pair) > risk.ReliefDeadline) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.Return, null, home.Id);
            uint amount = Math.Min(source.Soldiers - 10000, Math.Min(10000u, Capacity(leader)));
            var route = RouteFrom(source, pair.Land, pair.Naval, order, Policies(true), amount);
            if (route is not { Obstacle: false, HostileBuilding: false } || route.Days > risk.ReliefDeadline) return false;
            var danger = AssessMarch(source, home.Id, route, pair.Land, pair.Naval, amount,
                Ability(leader).Leadership, entering: true);
            return (danger?.Delivery(amount) ?? amount) >= needed;
        }
        return false;
    }
}
