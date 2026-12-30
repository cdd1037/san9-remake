using System.Collections.Immutable;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class BattlefieldAssessment(CorpsForces forces, MilitaryNavigation navigation,
    GarrisonIntel garrisons)
{
    private Dictionary<(int Target, int Deadline), long>? assignedTroops;
    private Dictionary<int, UnitState[]>? pressure;
    private readonly HashSet<int> attackDestinations = [];
    private Overview? overview;

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Holdings) overview = null;
        if (changes.Places || changes.Units || changes.Corps || changes.Diplomacy) assignedTroops = null;
        if (!changes.Routes) return;
        pressure = null;
        attackDestinations.Clear();
    }

    internal long Assigned(int target, int deadline = ResponseDays)
    {
        assignedTroops ??= [];
        if (!assignedTroops.TryGetValue((target, deadline), out long soldiers))
        {
            foreach (var unit in forces.World.Units)
                if (unit.OwnerId == forces.Owner && CanContribute(unit) &&
                    unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit } order &&
                    order.UnitId == target && (CoversApproach(unit, target) || navigation.ArrivesWithin(unit, order, deadline)))
                    soldiers += unit.Soldiers;
            assignedTroops[(target, deadline)] = soldiers;
        }
        return soldiers;
    }

    internal long StandingGuard(SettlementState site) => forces.Fortified(site) ? 10000 : 0;

    // DeploymentCandidate owns the visibility rule for newly issued orders across all work.
    internal UnitState[] Pressure(int home) => PressureBySite().GetValueOrDefault(home, []);

    private Dictionary<int, UnitState[]> PressureBySite()
    {
        if (pressure is null)
        {
            Dictionary<int, List<UnitState>> groups = [];
            foreach (var unit in forces.World.Units)
            {
                if (unit.OwnerId == forces.Owner || unit.Soldiers == 0 || !forces.DeploymentCandidate(unit)) continue;
                if (unit.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int main })
                    attackDestinations.Add(main);
                if (unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination })
                    attackDestinations.Add(destination);
                if (navigation.ProjectedOrder(unit) is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } ||
                    forces.GetSettlement(target) is not { } site || site.OwnerId == unit.OwnerId) continue;
                // Only an actual attack on a foreign objective creates a race for it.
                if (site.OwnerId != forces.Owner && (unit.Condition == UnitCondition.Confused ||
                    unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } attack ||
                    attack.SettlementId != target || PartnersAgainst(site, unit.OwnerId))) continue;
                if (!groups.TryGetValue(target, out var list)) groups[target] = list = [];
                list.Add(unit);
            }
            pressure = groups.ToDictionary(p => p.Key, p => p.Value.ToArray());
        }
        return pressure;
    }

    // Foreign-site pressure already excludes our columns, partners and confused attackers.
    internal HashSet<int> ThirdPartySieges(int owner)
    {
        HashSet<int> sites = [];
        foreach (var (id, attackers) in PressureBySite())
        {
            if (forces.GetSettlement(id)?.OwnerId != owner) continue;
            long incoming = 0;
            foreach (var unit in attackers)
            {
                if (AiPermissions.PlayerForce(forces.World, unit.OwnerId) ||
                    navigation.ApproachDays(unit, id) is not int eta || eta >= ResponseDays) continue;
                incoming += unit.Soldiers;
                if (incoming < 10000) continue;
                sites.Add(id);
                break;
            }
        }
        return sites;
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

    internal ReliefStrength ReliefDefense(SettlementState place, int deadline)
    {
        var attackers = Pressure(place.Id);
        long defenders = place.Soldiers, field = 0;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !CanContribute(unit) ||
                unit.EffectiveOrder is not { } order) continue;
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
        return new(defenders, field);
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
            foreach (var unit in Pressure(place.Id))
                if (navigation.ApproachDays(unit, place.Id) is < ResponseDays) threat += unit.Soldiers;
            long hold = Math.Max(StandingGuard(place), threat);
            uint recovery = place.Wounded > 0 && place.Soldiers < place.SoldierCapacity && threat == 0 &&
                !IsAttackDestination(place.Id) && forces.Rules.TryPlace(place, out var site) &&
                site.WoundedRecovery is int rate && forces.CanStartSettlementWork(place.Id)
                ? WoundedRecovery.Amount(place.Wounded, place.SoldierCapacity - place.Soldiers, rate, 0, engaged: false)
                : 0;
            homes.Add(place.Id, new(place, this) { Threat = threat, Reserve = hold, Recovery = recovery });
        }

        var attacks = new Dictionary<int, long>();
        var arrivals = new Dictionary<int, Post>();
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != owner || !FieldUnit(unit) || unit.EffectiveOrder is not { } order) continue;
            if (order.Kind == MilitaryOrderKind.AttackSettlement && CanContribute(unit) && order.SettlementId is int target)
                attacks[target] = attacks.GetValueOrDefault(target) + unit.Soldiers;
            if (order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                order.SettlementId is int id && homes.TryGetValue(id, out var receiver))
            {
                receiver.Incoming += unit.Soldiers;
                receiver.IncomingWounded += unit.Wounded;
                if (order.Kind == MilitaryOrderKind.Return || order.StationOfficers) arrivals.Add(unit.Id, receiver);
            }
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

    // Current soldiers may be about to depart. Count only replacements that
    // can serve before the next orders and before an enemy reaches the post.
    internal bool ExpectsGarrison(SettlementState home)
    {
        var post = Holdings.Homes[home.Id];
        if (post.Recovery > 0) return true;
        if (post.Incoming == 0) return false;
        int deadline = ReinforcementWindow;
        foreach (var enemy in Pressure(home.Id))
            if (navigation.ApproachDays(enemy, home.Id) is int days)
                deadline = Math.Min(deadline, days - 1);
        return deadline >= 0 && TimelyIncoming(home.Id, deadline) > 0;
    }

    internal long TimelyIncoming(int home, int deadline)
    {
        long timely = 0;
        foreach (var unit in forces.World.Units)
            if (unit.OwnerId == forces.Owner && CanContribute(unit) &&
                ReturningTo(unit, home) && navigation.ArrivesWithin(unit, unit.EffectiveOrder!, deadline))
                timely += unit.Soldiers;
        return timely;
    }

    internal long Defense(SettlementState target, int deadline = ResponseDays, IReadOnlySet<int>? interceptors = null)
    {
        long result = target.Soldiers;
        foreach (var unit in forces.World.Units)
        {
            if (!FieldUnit(unit) || unit.OwnerId != target.OwnerId) continue;
            if (interceptors?.Contains(unit.Id) == true || !unit.HasEnteredDailyCycle && unit.ServicePlaceId == target.Id ||
                CanContribute(unit) && ReturningTo(unit, target.Id) &&
                navigation.ArrivesWithin(unit, unit.EffectiveOrder!, deadline))
                result += unit.Soldiers;
        }
        return result;
    }

    internal bool PartnersAgainst(SettlementState target, int force) => force == forces.Owner ||
        Coalition(target) && forces.World.Simulation.Alliance!.MemberForceIds.Contains(force) ||
        forces.World.Simulation.AttackRequests.Any(r => r.TargetSettlementId == target.Id &&
            r.TargetForceId == target.OwnerId && r.RemainingXun > 0 &&
            (r.RequesterForceId == forces.Owner && r.RequestedForceId == force ||
             r.RequestedForceId == forces.Owner && r.RequesterForceId == force));

    internal MilitaryOrder? AssaultOrder(UnitState unit, SettlementState target) => CanContribute(unit) &&
        unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target.Id &&
        PartnersAgainst(target, unit.OwnerId) ? order : null;

    internal bool Coalition(SettlementState target) => forces.World.Simulation.Alliance is { } alliance &&
        alliance.MemberForceIds.Contains(forces.Owner) && alliance.TargetForceId == target.OwnerId;

    internal bool HasAssault(SettlementState target, int days)
    {
        foreach (var unit in forces.World.Units)
            if (AssaultOrder(unit, target) is { } order && navigation.ArrivesWithin(unit, order, days)) return true;
        return false;
    }

    // Both forecasts use the same uncommitted garrison and real commander limits.
    // Readiness and the fraction likely to march depend on the forecast horizon.
    internal (long Free, long Wave, uint Column) Mobilization(SettlementState from, long covered)
    {
        if (from.OwnerId is not int owner || owner == forces.Owner ||
            from.ConfusionDaysRemaining > 0 || !CanReceive(from) || !forces.StrategicOpponent(owner) ||
            navigation.Obstacle(from)) return default;
        long free = from.Soldiers - StandingGuard(from) - Holdings.Committed.GetValueOrDefault(from.Id);
        if (free < MinimumAttack(from) || free <= covered || forces.March is not { } march) return default;
        var (wave, best) = garrisons.Commandable(from, march);
        if (best < MinimumAttack(from)) return default;
        return (free, Math.Min(wave, free), (uint)Math.Min(best, free));
    }

    internal (long Troops, int Days) Counterattack(SettlementState from, SettlementState to, long covered)
    {
        if (from.Morale < AttackMorale || from.OwnerId is not int owner || forces.March is not { } march) return default;
        var (free, wave, column) = Mobilization(from, covered);
        if (column == 0) return default;
        long expected = Math.Min(wave, free * (30 + 10 * forces.Caution) / 100);
        if (!forces.Fortified(to)) expected = Math.Max(expected, column);
        // An outpost can send its best column before the city can issue new orders.
        long immediate = to.OwnerId == forces.Owner && to.Kind == SettlementKind.City && !forces.Fortified(from)
            ? Math.Max(expected, column) : expected;
        if (immediate <= covered) return default;
        int limit = expected > covered ? ResponseDays : ReinforcementWindow;
        var travel = forces.Rules.Travel(march.Land, march.Naval, column);
        if (travel.OptimisticDays(forces.Rules.SettlementArea(from), forces.Rules.SettlementArea(to)) > limit ||
            navigation.OpenRoadDays(owner, from, to, travel, limit) is not int days) return default;
        return (days <= ReinforcementWindow ? immediate : expected, days);
    }

    // One offensive can pin at most one rival. Keep the two strongest reachable
    // responses so every proposed departure can be priced without another search.
    internal Flanks SurveyFront(SettlementState home, long covered)
    {
        var geography = forces.Geography;
        if (geography.Sheltered(home.Id, forces.Owner)) return default;
        bool frontier = false;
        int? rival = null;
        long worst = 0, second = 0;
        foreach (var other in forces.Nearby(home))
        {
            if (other.OwnerId is not int owner || owner == forces.Owner || !forces.StrategicOpponent(owner) ||
                other.Durability <= 0 || other.Facility?.BuilderUnitId is not null || geography.Sheltered(other.Id, owner)) continue;
            frontier = true;
            long response = Counterattack(other, home, Math.Max(covered, second)).Troops;
            if (response > worst) (rival, worst, second) = (other.Id, response, worst);
            else second = Math.Max(second, response);
        }
        return new(frontier, rival, worst, second);
    }
}
