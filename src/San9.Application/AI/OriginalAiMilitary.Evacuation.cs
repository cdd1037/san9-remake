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
                s.Kind == SettlementKind.City && CanReceive(s));
            if (home.Kind == SettlementKind.City && !hasCity) continue;
            // A viable sortie can still stop a breach.
            if (home.Soldiers >= 16000 && People(home.Id).Length >= 2)
            {
                if (risk.Breach && risk.WallDays > 1) continue;
                if (!risk.Breach && home.Soldiers - SortieReserve(home, true) >= Math.Max(8000, risk.Incoming) &&
                    Pressure(home.Id, Advanced).Any(u => OrderQuery.IsUnansweredSiege(u.Id, home.Id))) continue;
            }
            if (HasRescue(home, ref risk, out int lastArrival)) continue;
            var people = CommandersAt(home.Id);
            bool key = Fortified(home);
            bool entire = !key && lastArrival == 0 && people.Length <= 5 &&
                World.Officers.Count(p => p.OwnerId == Owner && p.SettlementId == home.Id &&
                    p.IsServing && !p.IsDormant) == people.Length;
            if (!entire && people.Length < 2) continue;
            var targets = Places.Where(s => s.Id != home.Id && s.ConfusionDaysRemaining == 0 &&
                    Local(home.Id, s.Id) && Pressure(s.Id, Advanced).Length == 0 && !IsAttackDestination(s.Id))
                .OrderByDescending(s => s.Kind == SettlementKind.City)
                .ThenBy(s => rules.SettlementArea(s).DistanceTo(rules.SettlementArea(home))).Take(2);
            var ranked = EvacuationPriority(home, risk, people, hasCity);
            int holdValue = home.Kind == SettlementKind.City ? 1500 : key ? 1200 : 600;
            int caution = GarrisonCaution();
            long best = 0;
            DeployUnitCommand? choice = null;
            foreach (var target in targets)
            {
                long space = FreeCapacity(target);
                if (space == 0) continue;
                var order = new MilitaryOrder(MilitaryOrderKind.Return, null, target.Id);
                // Keep a delaying force where it buys time. Ties favor staying, then partial withdrawal.
                if (people.Length >= 2)
                    Consider(Math.Min(space, home.Soldiers - Math.Max(1000L, home.Soldiers / (key ? 2 : 3))),
                        Math.Min(5, people.Length - 1), false);
                if (entire && space >= home.Soldiers && Capacity(people[0]) >= home.Soldiers)
                    Consider(home.Soldiers, people.Length, true);

                void Consider(long amount, int count, bool all)
                {
                    if (amount < (all ? 1 : 1000)) return;
                    var members = ranked.Take(count).Select(p => p.Person).ToArray();
                    var plan = PlanSortie(home, members, (uint)amount, order, target, null, true, true, 0, Corps.Treasury.Money);
                    if (plan is not { Route: { Days: <= ResponseDays, Obstacle: false, HostileBuilding: false, HostileRegion: false } } ||
                        all && plan.Command.Soldiers != home.Soldiers) return;
                    long saved = plan.Command.Soldiers;
                    int holdDays = risk.DaysHolding(home.Soldiers - saved);
                    if (lastArrival > 0 && holdDays <= lastArrival) return;
                    int lostDays = risk.FallDays - holdDays;
                    // Compare in troop equivalents. Later and longer evacuations have more uncertainty.
                    long benefit = saved + ranked.Take(count).Sum(p => p.Value);
                    long cost = lostDays * holdValue + 100 * risk.FallDays + 80 * plan.Route.Days + (25 - caution) * 50;
                    if (benefit - cost <= best) return;
                    best = benefit - cost;
                    choice = plan.Command;
                }
            }
            if (choice is not null) Send(choice);
        }
    }

    private (OfficerState Person, int Value)[] EvacuationPriority(SettlementState home, SiegeForecast risk,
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
            .ThenByDescending(p => p.Value).ToArray();
    }

    private bool HasRescue(SettlementState home, ref SiegeForecast risk, out int lastArrival)
    {
        lastArrival = 0;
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
            lastArrival = day + 1;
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
            var route = RouteFrom(source, pair.Land, pair.Naval, order, Policies(true),
                Math.Min(source.Soldiers - 10000, Math.Min(10000u, Capacity(leader))));
            return route is { Obstacle: false, HostileBuilding: false } && route.Days <= risk.ReliefDeadline;
        }
        return false;
    }
}
