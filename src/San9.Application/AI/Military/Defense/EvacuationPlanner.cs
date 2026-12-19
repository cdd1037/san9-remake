using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed partial class EvacuationPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges,
    FormationPlanner formations)
{
    internal void Evacuate()
    {
        if (forces.Force.IsBarbarian) return;
        foreach (var home in forces.Places)
        {
            if (!orders.More) break;
            if (home.Soldiers == 0 || home.ConfusionDaysRemaining > 0 || battlefield.Pressure(home.Id, forces.Advanced).Length == 0 ||
                forces.People(home.Id).Length == 0 || sieges.Withdrawing(home)) continue;
            var risk = sieges.Forecast(home);
            if (risk.FallDays > ReinforcementWindow || risk.Incoming == 0) continue;
            bool hasCity = forces.World.Settlements.Any(s => s.OwnerId == forces.Owner && s.Id != home.Id &&
                s.Kind == SettlementKind.City && CanReceive(s) && !sieges.Withdrawing(s));
            if (home.Kind == SettlementKind.City && !hasCity) continue;
            if (CanHold(home, risk) || HasRescue(home, ref risk)) continue;
            WithdrawGarrison(home, risk, hasCity);
        }
        if (orders.More) RedirectRelief();
    }

    private bool CanHold(SettlementState home, SiegeForecast risk)
    {
        var attackers = battlefield.Pressure(home.Id, forces.Advanced);
        var area = forces.Rules.SettlementArea(home);
        // Fire alone cannot occupy an empty post. A ranged siege formation can stop short of it.
        if (!attackers.Any(u => u.DepartureDaysRemaining < ReinforcementWindow &&
            (new MapOccupancy(u.Position, forces.Rules.UnitFootprint(u)).IntersectsExpanded(area, MapCoordinates.UnitsPerCell) ||
             forces.Rules.Formation(u).Attack is { RangedSiege: false, RequiresWaterContact: false } &&
             navigation.ApproachDays(u, home.Id) <= ReinforcementWindow))) return true;

        if (home.Soldiers >= 16000 && forces.People(home.Id).Length >= 2)
        {
            long available = home.Soldiers - sieges.SortieReserve(home, true);
            if (risk.Breach && risk.WallDays > 1 && available >= 8000 &&
                attackers.Any(u => forces.Breaching(u.FormationId))) return true;
            if (!risk.Breach && available >= Math.Max(8000, risk.Incoming) &&
                attackers.Any(u => navigation.OrderQuery.IsUnansweredSiege(u.Id, home.Id))) return true;
        }

        // Count only exchanges possible before the predicted loss. Do not sell days at a flat price.
        if (risk.FallDays <= 1 || forces.Rules.Place(home).Combat is not { } defense) return false;
        var reply = forces.Rules.FacilityAttack(home);
        if (reply.Attack is null) return false;
        var garrison = new CombatStrength(home.Soldiers, home.Morale, sieges.GarrisonLeadership(home.Id), 1, 10);
        foreach (var enemy in attackers)
        {
            int days = risk.FallDays - 1 - enemy.DepartureDaysRemaining;
            if (days <= 0 || forces.Rules.CombatFormation(enemy) is not { } formation) continue;
            var body = new MapOccupancy(enemy.Position, forces.Rules.UnitFootprint(enemy));
            int range = forces.Rules.AttackRange(reply.Attack, area, body, false);
            if (range <= 0 || !area.IntersectsExpanded(body, range)) continue;
            long losses = (long)days * CombatMath.TroopDamage(garrison, sieges.FieldStrength(enemy), defense, formation,
                false, 0, reply.UsesRockfallPower);
            if (Math.Min(losses, enemy.Soldiers) >= home.Soldiers ||
                attackers.Length == 1 && losses >= enemy.Soldiers) return true;
        }
        return false;
    }

    private void WithdrawGarrison(SettlementState home, SiegeForecast risk, bool hasCity)
    {
        if (!forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int marchId) ||
            !forces.Rules.Formations.TryGetValue(marchId, out var march)) return;
        var targets = forces.Places.Where(s => s.Id != home.Id && s.ConfusionDaysRemaining == 0 &&
                navigation.TravelEstimate(home, s, (marchId, forces.Rules.BasicNavalFormationId)) <= ResponseDays &&
                battlefield.Pressure(s.Id, forces.Advanced).Length == 0 &&
                !battlefield.IsAttackDestination(s.Id) && battlefield.FreeCapacity(s) > 0)
            .OrderByDescending(s => s.Kind == SettlementKind.City)
            .ThenBy(s => forces.MarchDays(home, s)).ToArray();
        if (targets.Length == 0) return;
        int seats = Math.Min(5, march.OfficerCapacity);
        uint capacity = march.SoldierCapacity;
        long cost = march.DeploymentCost;
        if (forces.Rules.BasicNavalFormationId is int navy)
        {
            var ship = forces.Rules.Formations[navy];
            seats = Math.Min(seats, ship.OfficerCapacity);
            capacity = Math.Min(capacity, ship.SoldierCapacity);
            cost += ship.DeploymentCost;
        }
        var commanders = forces.CommandersAt(home.Id);
        var ranked = commanders.Length > seats ? EvacuationPriority(home, risk, commanders, hasCity) : commanders;
        while (orders.More && home.Soldiers > 0)
        {
            var people = forces.CommandersAt(home.Id);
            if (people.Length == 0) break;
            int maxTeams = Math.Min(people.Length, orders.Remaining);
            if (cost > 0) maxTeams = (int)Math.Min(maxTeams, forces.Corps.Treasury.Money / cost);
            if (maxTeams <= 0) break;
            // Exclude unsafe or full destinations before reserving officers for a second team.
            var receivers = targets.Select(target => (Target: target, Space: battlefield.FreeCapacity(target),
                    Order: new MilitaryOrder(MilitaryOrderKind.Return, null, target.Id)))
                .Where(t => t.Space > 0 && Safe(navigation.RouteFrom(home, marchId, forces.Rules.BasicNavalFormationId, t.Order, forces.Policies(true))))
                .Take(2).ToArray();
            long total = Math.Min(home.Soldiers, receivers.Sum(t => t.Space));
            if (total == 0) break;
            Sortie? best = null;
            long bestArrival = 0;
            foreach (var (target, space, order) in receivers)
            {
                var (members, soldiers) = WithdrawalTeam(total, space, people, ranked, seats, capacity, maxTeams);
                var plan = formations.PlanSortie(home, members, soldiers, order, target, null, true, true, 0, forces.Corps.Treasury.Money);
                if (plan is null || !Safe(plan.Route)) continue;
                long arrival = risks.ReturnRisk(home, plan)?.Delivery(plan.Command.Soldiers) ?? plan.Command.Soldiers;
                if (arrival == 0) continue;
                if (best is null || arrival > bestArrival || arrival == bestArrival && plan.Route.Days < best.Route.Days)
                {
                    bestArrival = arrival;
                    best = plan;
                }
            }
            if (best is null || !orders.Send(best.Command)) break;
            home = forces.GetSettlement(home.Id)!;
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
            capacity += Math.Min(forces.Capacity(commanders[teams++]), troopLimit);
        var leader = commanders[0];
        long first = Math.Min(forces.Capacity(leader), troopLimit);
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
        var area = forces.Rules.SettlementArea(home);
        foreach (var enemy in battlefield.Pressure(home.Id, forces.Advanced))
        {
            if (forces.World.Forces.Any(f => f.Id == enemy.OwnerId && f.IsBarbarian)) continue;
            if (enemy.DepartureDaysRemaining >= risk.FallDays || navigation.ApproachDays(enemy, home.Id) is not int eta ||
                sieges.FirstFireDays(home, enemy, eta) >= risk.FallDays) continue;
            // Even distant fire may cause a loss with no city to escape to.
            groups.TryAdd(enemy.OwnerId, default);
            var formation = forces.Rules.Formation(enemy);
            bool close = new MapOccupancy(enemy.Position, forces.Rules.UnitFootprint(enemy))
                .IntersectsExpanded(area, MapCoordinates.UnitsPerCell);
            if (!close && (formation.Attack?.RangedSiege == true || eta > risk.FallDays)) continue;
            var group = groups.GetValueOrDefault(enemy.OwnerId);
            groups[enemy.OwnerId] = (group.Count + 1, group.Doubles || formation.DoublesCapture);
        }
        int Risk(OfficerState person)
        {
            var a = forces.Ability(person);
            int highest = Math.Max(Math.Max(a.Leadership, a.War), Math.Max(a.Intelligence, a.Politics));
            bool mount = forces.World.Treasures.Any(t => t.HolderId == person.Id && forces.Treasures.Items[t.Id].EscapeMount);
            int chance = 0;
            foreach (var group in groups.Values)
                chance = Math.Max(chance, BattleCaptureRules.Chance(forces.Companion.UseHighestAbilityForCapture ? highest : a.War,
                    group.Count, BattleRank.Middle, hasCity, mount, group.Doubles, forces.Companion.NoRetreatCaptureBonus));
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
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !Active(unit) || unit.EffectiveOrder is not { } order) continue;
            if (ReturningTo(unit, home.Id))
            {
                int? eta = unit.ActiveWaypoint is null ? navigation.UnitTo(unit, home.Id)?.Days + unit.DepartureDaysRemaining
                    : navigation.WaypointArrival(unit);
                if (eta is not int days || days > ReinforcementWindow || unit.Soldiers == 0) continue;
                arrivals[Math.Max(1, days) - 1] += unit.Soldiers;
                continue;
            }
            if (order is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int target } ||
                forces.GetUnit(target) is not { } enemy || navigation.ProjectedOrder(enemy)?.SettlementId != home.Id ||
                !navigation.ArrivesWithin(unit, order, risk.FallDays)) continue;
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
            foreach (var attacker in battlefield.Pressure(home.Id, forces.Advanced))
            {
                if (risk.Breach && !forces.Breaching(attacker.FormationId) ||
                    navigation.ApproachDays(attacker, home.Id) is not int eta ||
                    sieges.FirstFireDays(home, attacker, eta) >= risk.FallDays) continue;
                threat += attacker.Soldiers;
                covered += Math.Min(intercepted.GetValueOrDefault(attacker.Id), attacker.Soldiers);
            }
            if (threat > 0 && covered >= threat) return true;
        }
        if (risk.WallDays <= ReinforcementWindow || !forces.Fortified(home) || risk.Incoming <= home.Soldiers) return false;
        long needed = risk.Losses!.Max() + 1 - home.Soldiers;
        if (needed > 10000 || battlefield.FreeCapacity(home) < needed) return false;
        foreach (var source in forces.Places)
        {
            if (source.Id == home.Id || source.ConfusionDaysRemaining > 0 || source.Soldiers < 10000L + needed ||
                battlefield.Pressure(source.Id, forces.Advanced).Length > 0 ||
                forces.CommandersAt(source.Id).FirstOrDefault() is not { } leader ||
                forces.Capacity(leader) < needed ||
                formations.Basic([leader], true) is not { } pair || navigation.TravelEstimate(source, home, pair) > risk.ReliefDeadline) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.Return, null, home.Id);
            uint amount = Math.Min(source.Soldiers - 10000, Math.Min(10000u, forces.Capacity(leader)));
            var route = navigation.RouteFrom(source, pair.Land, pair.Naval, order, forces.Policies(true), amount);
            if (route is not { Obstacle: false, HostileBuilding: false } || route.Days > risk.ReliefDeadline) continue;
            var danger = risks.AssessMarch(source, home.Id, route, pair.Land, pair.Naval, amount,
                forces.Ability(leader).Leadership, entering: true);
            if ((danger?.Delivery(amount) ?? amount) >= needed) return true;
        }
        return false;
    }
}
