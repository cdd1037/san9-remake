using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int ResponseDays = 20;

    // Compare a later contribution with troops already in position.
    private static long TimelyStrength(long troops, long days) => troops * ResponseDays / (ResponseDays + days);

    private Route? UnitTo(UnitState unit, int home) =>
        RouteTo(unit, new(MilitaryOrderKind.Return, null, home), unit.Id);

    private static bool CanReceive(SettlementState place) => !place.IsDormant && !place.IsDestroyed &&
        place.Durability > 0 && place.CanHostPersons && place.Facility?.BuilderUnitId is null;

    private UnitState[] Pressure(int home, bool includeNew = false)
    {
        Refresh();
        if (pressure is null)
        {
            Dictionary<int, List<UnitState>> groups = [];
            foreach (var unit in World.Units)
            {
                if (!Active(unit) || unit.OwnerId == Owner || unit.Soldiers == 0) continue;
                if (unit.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int main })
                {
                    if (unit.HasEnteredDailyCycle)
                    {
                        if (!mainAttacks.TryGetValue(main, out var attackers)) mainAttacks[main] = attackers = [];
                        attackers.Add(unit);
                    }
                    if (DeploymentCandidate(unit)) attackDestinations.Add(main);
                }
                if (DeploymentCandidate(unit) &&
                    unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination })
                    attackDestinations.Add(destination);
                if (ProjectedOrder(unit) is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } ||
                    engine.GetSettlement(target)?.OwnerId != Owner) continue;
                if (!groups.TryGetValue(target, out var list)) groups[target] = list = [];
                list.Add(unit);
            }
            pressureWithNew = groups.ToDictionary(p => p.Key, p => p.Value.ToArray());
            pressure = pressureWithNew.ToDictionary(p => p.Key, p =>
                p.Value.All(u => u.HasEnteredDailyCycle) ? p.Value : p.Value.Where(u => u.HasEnteredDailyCycle).ToArray());
        }
        return (includeNew ? pressureWithNew! : pressure).GetValueOrDefault(home, []);
    }

    // A projected detour through a different building does not make the original destination safe to strip.
    private bool IsAttackDestination(int home)
    {
        _ = Pressure(home);
        return attackDestinations.Contains(home);
    }

    // A defender waiting at the attacked gate and the incoming unit are moving towards each other.
    // Time to the enemy's current position alone would discount the defender and keep launching teams.
    private bool CoversApproach(UnitState defender, int target) => !defender.HasEnteredDailyCycle &&
        defender.ServicePlaceId is int home && engine.GetUnit(target) is { } attacker &&
        ProjectedOrder(attacker) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination } &&
        destination == home && ApproachDays(attacker, home) < ResponseDays;

    private int? ApproachDays(UnitState unit, int home)
    {
        if (unit.ActiveWaypoint is not null && unit.EffectiveOrder?.SettlementId == home)
            return WaypointArrival(unit);
        var route = unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } attack &&
            attack.SettlementId == home ? RouteTo(unit, attack, unit.Id) : UnitTo(unit, home);
        return route is null ? null : (int)Math.Min(int.MaxValue, (long)route.Days + unit.DepartureDaysRemaining);
    }

    // Incoming troops occupy space even when too late to fight. A service assignment alone is not an arrival.
    private long FreeCapacity(SettlementState place)
    {
        if (place.OwnerId == Owner && Holdings.Homes.TryGetValue(place.Id, out var home)) return home.Room;
        long space = (long)place.SoldierCapacity - place.Soldiers - place.Wounded;
        foreach (var unit in World.Units)
            if (unit.OwnerId == place.OwnerId && FieldUnit(unit) && ReturningTo(unit, place.Id))
                space -= (long)unit.Soldiers + unit.Wounded;
        return Math.Max(0, space);
    }

    private static bool ReturningTo(UnitState unit, int home) => unit.EffectiveOrder is
        { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int destination } && destination == home;

    private long ReliefDefense(SettlementState place, int deadline, UnitState[] attackers, long fieldLimit = long.MaxValue)
    {
        long defenders = place.Soldiers, field = 0;
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != Owner || !Active(unit) || unit.EffectiveOrder is not { } order) continue;
            bool defending = order.Kind switch
            {
                MilitaryOrderKind.Return or MilitaryOrderKind.Transport =>
                    order.SettlementId == place.Id && ArrivesWithin(unit, order, deadline),
                MilitaryOrderKind.AttackUnit => attackers.Any(a => a.Id == order.UnitId) &&
                    ArrivesWithin(unit, order, deadline),
                MilitaryOrderKind.Move => unit.ServicePlaceId == place.Id &&
                    rules.RegionAt(unit.Position) == rules.RegionAt(rules.Place(place).Position) &&
                    ApproachDays(unit, place.Id) <= Math.Min(deadline, 5),
                _ => false
            };
            if (!defending) continue;
            if (ReturningTo(unit, place.Id)) defenders += unit.Soldiers;
            else field += unit.Soldiers;
        }
        return defenders + Math.Min(field, fieldLimit);
    }
}
