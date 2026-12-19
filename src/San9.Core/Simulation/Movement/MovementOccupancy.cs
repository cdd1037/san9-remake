using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Shared building geometry and local unit positions. Passage depends on the current world.</summary>
internal sealed class MovementOccupancy
{
    internal MilitaryRulebook Rules { get; }
    private BuildingLayout layout;
    private readonly SortedDictionary<int, MapOccupancy> units = [];

    internal MovementOccupancy(IWorldQuery world, MilitaryRulebook rules, bool includeUnits = true)
    {
        Rules = rules;
        layout = rules.Buildings(world.Settlements);
        if (includeUnits)
            foreach (var unit in world.Units.Values) Set(unit);
    }

    internal bool BlocksContact(WorldPosition position, int? target) => layout.BlocksContact(position, target);

    internal static IReadOnlyList<MapOccupancy> Snapshot(WorldSnapshot world, MilitaryRulebook rules, int owner, UnitPolicies policies, bool includeUnits,
        int? movingUnit = null)
    {
        var query = new WorldQuery(world);
        return new MovementOccupancy(query, rules, includeUnits).Query(query, owner, policies, movingUnit);
    }

    internal static IReadOnlyList<MapOccupancy> ForBuildings(IWorldQuery world, MilitaryRulebook rules, int owner, UnitPolicies policies) =>
        new MovementOccupancy(world, rules, includeUnits: false).Query(world, owner, policies);

    internal void RefreshBuilding(IWorldQuery world, SettlementState place)
    {
        if (!layout.Matches(place)) layout = Rules.Buildings(world.Settlements);
    }

    internal void Set(UnitState unit)
    {
        if (unit.FormationId is null) RemoveUnit(unit.Id);
        else units[unit.Id] = new(unit.Position, Rules.UnitFootprint(unit)) { Object = new(unit.Id, false) };
    }

    internal void RemoveUnit(int id) => units.Remove(id);

    internal IReadOnlyList<MapOccupancy> Query(IWorldQuery world, int owner, UnitPolicies policies, int? movingUnit = null, int? entry = null, UnitState? mover = null)
    {
        mover ??= movingUnit is int moving ? world.Units.GetValueOrDefault(moving) : null;
        // Combat can turn the target's territory hostile mid-march. A pursuer
        // must not enter its footprint and become trapped on the first hit.
        bool Opponent(int other) => mover is null ? MilitaryDiplomacy.AutomaticEnemy(world, owner, other)
            : MilitaryDiplomacy.ApproachEnemy(world, mover, other);
        var mission = mover?.EffectiveOrder;
        int? attackTarget = mission?.Kind == MilitaryOrderKind.AttackSettlement ? mission.SettlementId : null;
        var result = new List<MapOccupancy>(layout.Buildings.Length + units.Count);
        foreach (var (id, area, work, range) in layout.Buildings)
        {
            if (id == entry) continue;
            var place = world.Settlements[id];
            bool blocks = work || place.OwnerId is int holder && Opponent(holder);
            bool avoidFire = blocks && range > 0 && id != attackTarget && place.OwnerId != owner && FacilityCombat.Active(place);
            result.Add(area with
            {
                Hard = blocks,
                Avoidance = blocks ? NavigationAvoidance.Facility : NavigationAvoidance.None,
                FireRange = avoidFire ? range : 0
            });
        }
        foreach (var (id, area) in units)
        {
            if (id == movingUnit) continue;
            var unit = world.Units[id];
            if (unit.IsEmbedded || unit.IsPersonnel) continue;
            bool enemy = unit.OwnerId != owner;
            if (!enemy && unit.DepartureDaysRemaining > 0) continue;
            bool hard = enemy && policies.AttackApproachingEnemies && Opponent(unit.OwnerId);
            result.Add(area with { Hard = hard,
                SharesDestination = !enemy && mission is not null && mission == unit.EffectiveOrder &&
                    mover!.ActiveWaypoint == unit.ActiveWaypoint,
                Avoidance = enemy ? NavigationAvoidance.Hostile : NavigationAvoidance.Friendly });
        }
        return result;
    }
}
