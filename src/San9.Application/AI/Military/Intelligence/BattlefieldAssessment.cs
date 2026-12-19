using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class BattlefieldAssessment(CorpsForces forces, MilitaryNavigation navigation,
    GarrisonIntel garrisons)
{
    private readonly Dictionary<int, long> reserves = [];
    private Dictionary<int, long>? assignedTroops;
    private Dictionary<int, UnitState[]>? pressure;
    private Dictionary<int, UnitState[]>? pressureWithNew;
    private readonly Dictionary<int, List<UnitState>> mainAttacks = [];
    private readonly HashSet<int> attackDestinations = [];
    private Overview? overview;

    internal void Invalidate(MilitaryChanges changes)
    {
        reserves.Clear();
        if (changes.Holdings) overview = null;
        if (changes.Places || changes.Units || changes.Corps || changes.Diplomacy) assignedTroops = null;
        if (!changes.Routes) return;
        pressure = pressureWithNew = null;
        mainAttacks.Clear();
        attackDestinations.Clear();
    }

    internal IReadOnlyList<UnitState> MainAttackers(int home) => mainAttacks.TryGetValue(home, out var units) ? units : [];

    internal long Assigned(int target)
    {
        assignedTroops ??= [];
        if (!assignedTroops.TryGetValue(target, out long soldiers))
        {
            foreach (var unit in forces.World.Units)
                if (unit.OwnerId == forces.Owner && Active(unit) && unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit } order &&
                    order.UnitId == target && (CoversApproach(unit, target) || navigation.ArrivesWithin(unit, order, ResponseDays)))
                    soldiers += unit.Soldiers;
            assignedTroops[target] = soldiers;
        }
        return soldiers;
    }

    internal long Reserve(SettlementState s)
    {
        if (!reserves.TryGetValue(s.Id, out long reserve))
            reserves[s.Id] = reserve = Math.Max(forces.Fortified(s) ? 10000L : 0, Pressure(s.Id).Sum(u => (long)u.Soldiers) * 2 / 3);
        return reserve;
    }

    internal UnitState[] Pressure(int home, bool includeNew = false)
    {
        if (pressure is null)
        {
            Dictionary<int, List<UnitState>> groups = [];
            foreach (var unit in forces.World.Units)
            {
                if (!Active(unit) || unit.OwnerId == forces.Owner || unit.Soldiers == 0) continue;
                if (unit.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int main })
                {
                    if (unit.HasEnteredDailyCycle)
                    {
                        if (!mainAttacks.TryGetValue(main, out var attackers)) mainAttacks[main] = attackers = [];
                        attackers.Add(unit);
                    }
                    if (forces.DeploymentCandidate(unit)) attackDestinations.Add(main);
                }
                if (forces.DeploymentCandidate(unit) &&
                    unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination })
                    attackDestinations.Add(destination);
                if (navigation.ProjectedOrder(unit) is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } ||
                    forces.GetSettlement(target)?.OwnerId != forces.Owner) continue;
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
    internal bool IsAttackDestination(int home)
    {
        _ = Pressure(home);
        return attackDestinations.Contains(home);
    }

    // A defender waiting at the attacked gate and the incoming unit are moving towards each other.
    // Time to the enemy's current position alone would discount the defender and keep launching teams.
    private bool CoversApproach(UnitState defender, int target) => !defender.HasEnteredDailyCycle &&
        defender.ServicePlaceId is int home && forces.GetUnit(target) is { } attacker &&
        navigation.ProjectedOrder(attacker) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination } &&
        destination == home && navigation.ApproachDays(attacker, home) < ResponseDays;

    // Incoming troops occupy space even when too late to fight. A service assignment alone is not an arrival.
    internal long FreeCapacity(SettlementState place)
    {
        if (place.OwnerId == forces.Owner && Holdings.Homes.TryGetValue(place.Id, out var home)) return home.Room;
        long space = (long)place.SoldierCapacity - place.Soldiers - place.Wounded;
        foreach (var unit in forces.World.Units)
            if (unit.OwnerId == place.OwnerId && FieldUnit(unit) && ReturningTo(unit, place.Id))
                space -= (long)unit.Soldiers + unit.Wounded;
        return Math.Max(0, space);
    }

    internal long ReliefDefense(SettlementState place, int deadline, UnitState[] attackers, long fieldLimit = long.MaxValue)
    {
        long defenders = place.Soldiers, field = 0;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !Active(unit) || unit.EffectiveOrder is not { } order) continue;
            bool defending = order.Kind switch
            {
                MilitaryOrderKind.Return or MilitaryOrderKind.Transport =>
                    order.SettlementId == place.Id && navigation.ArrivesWithin(unit, order, deadline),
                MilitaryOrderKind.AttackUnit => attackers.Any(a => a.Id == order.UnitId) &&
                    navigation.ArrivesWithin(unit, order, deadline),
                MilitaryOrderKind.Move => unit.ServicePlaceId == place.Id &&
                    forces.Rules.RegionAt(unit.Position) == forces.Rules.RegionAt(forces.Rules.Place(place).Position) &&
                    navigation.ApproachDays(unit, place.Id) <= Math.Min(deadline, 5),
                _ => false
            };
            if (!defending) continue;
            if (ReturningTo(unit, place.Id)) defenders += unit.Soldiers;
            else field += unit.Soldiers;
        }
        return defenders + Math.Min(field, fieldLimit);
    }

    internal Overview Holdings => overview ??= ReadHoldings();

    // One ledger for defense, staging and supply. Arrivals occupy space regardless
    // of ETA. Only the consumer with a real deadline may count them in a battle.
    private Overview ReadHoldings()
    {
        int owner = forces.Owner;
        var homes = new Dictionary<int, Post>();
        foreach (var place in forces.World.Settlements)
        {
            if (place.OwnerId != owner || !CanReceive(place)) continue;
            long threat = 0;
            foreach (var unit in Pressure(place.Id, forces.Advanced)) threat += unit.Soldiers;
            long hold = threat > 0 && threat >= place.Soldiers ? place.Soldiers :
                Math.Max(forces.Fortified(place) ? 10000L : 0, threat * 2 / 3);
            homes.Add(place.Id, new(place) { Threat = threat, Reserve = hold });
        }

        var attacks = new Dictionary<int, long>();
        var arrivals = new Dictionary<int, Post>();
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != owner || !FieldUnit(unit) || unit.EffectiveOrder is not { } order) continue;
            if (order.Kind == MilitaryOrderKind.AttackSettlement && Active(unit) && order.SettlementId is int target)
                attacks[target] = attacks.GetValueOrDefault(target) + unit.Soldiers;
            if (order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                order.SettlementId is int id && homes.TryGetValue(id, out var receiver))
            {
                receiver.Incoming += unit.Soldiers;
                receiver.IncomingWounded += unit.Wounded;
                if (order.Kind == MilitaryOrderKind.Return || order.StationOfficers) arrivals.Add(unit.Id, receiver);
            }
            if (order.Kind == MilitaryOrderKind.Transport || order.Construction is { } plan &&
                forces.Policy.OrdinaryFacilityIds.Contains(plan.FacilityTypeId)) continue;
            if (unit.ServicePlaceId is int service && homes.TryGetValue(service, out var origin))
                origin.FieldCredit += ((long)unit.Soldiers + unit.Wounded) / 2;
        }

        var traveling = forces.Travelers;
        foreach (var officer in forces.World.Officers)
        {
            if (officer.OwnerId != owner || !officer.IsServing || officer.IsDormant) continue;
            if (officer.UnitId is int unit)
            {
                if (arrivals.TryGetValue(unit, out var receiver)) receiver.Staff++;
            }
            else if (officer.SettlementId is int home && homes.TryGetValue(home, out var post))
            {
                post.Staff++;
                if (!traveling.Contains(officer.Id)) post.Present++;
            }
        }
        return new(homes, attacks);
    }

    internal long Defense(SettlementState target, int deadline = ResponseDays, IReadOnlySet<int>? interceptors = null)
    {
        long result = target.Soldiers;
        foreach (var unit in forces.World.Units)
        {
            if (!FieldUnit(unit) || unit.OwnerId != target.OwnerId) continue;
            if (interceptors?.Contains(unit.Id) == true || !unit.HasEnteredDailyCycle && unit.ServicePlaceId == target.Id ||
                Active(unit) && unit.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport } order &&
                order.SettlementId == target.Id && navigation.ArrivesWithin(unit, order, deadline))
                result += unit.Soldiers;
        }
        return result;
    }

    internal bool PartnersAgainst(SettlementState target, int force) => force == forces.Owner ||
        Coalition(target) && forces.World.Simulation.Alliance!.MemberForceIds.Contains(force) ||
        forces.World.Simulation.AttackRequests.Any(r => r.RequestedForceId == force && r.TargetSettlementId == target.Id &&
            r.RequesterForceId == forces.Owner && r.RemainingXun > 0);

    internal MilitaryOrder? AssaultOrder(UnitState unit, SettlementState target) => Active(unit) &&
        unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target.Id &&
        PartnersAgainst(target, unit.OwnerId) ? order : null;

    internal AttackSupport Committed(SettlementState target, int days)
    {
        long total = 0;
        var mix = new AssaultMix();
        foreach (var unit in forces.World.Units)
        {
            if (AssaultOrder(unit, target) is not { } order || !navigation.ArrivesWithin(unit, order, days)) continue;
            if (unit.OwnerId == forces.Owner)
            {
                // Wounds indicate pressure, not an observed daily rate. Never discount marching units.
                long risk = target.Soldiers > 0 && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == target.Id
                    ? Math.Min(unit.Soldiers / 2, unit.Soldiers / 5L + unit.Wounded) : 0;
                mix = mix.Add(forces.IsSiege(unit.FormationId), unit.Soldiers, risk);
            }
            total += unit.Soldiers;
        }
        return new(mix, total);
    }

    internal bool Coalition(SettlementState target) => forces.World.Simulation.Alliance is { } alliance &&
        alliance.MemberForceIds.Contains(forces.Owner) && alliance.TargetForceId == target.OwnerId;

    // Both the main defensive priority and reserve checks on other fronts
    // use the same mobilizable garrison. A city with low morale can still
    // defend its own walls but cannot immediately exploit our departure.
    internal long MobileThreat(SettlementState rival, Overview facts, int percent, long floor = 0)
    {
        if (rival.OwnerId is not int enemy || enemy == forces.Owner || rival.Soldiers < 20000 ||
            rival.Morale < 90 || rival.ConfusionDaysRemaining > 0 || !CanReceive(rival) ||
            !forces.Fortified(rival) || !forces.StrategicOpponent(enemy)) return 0;
        long mobile = rival.Soldiers - 10000L - facts.Committed.GetValueOrDefault(rival.Id);
        long threat = mobile * percent / 100;
        if (threat <= floor) return 0;
        var force = forces.World.Forces.First(f => f.Id == enemy);
        return Math.Min(threat, garrisons.Commandable(rival, force));
    }
}
