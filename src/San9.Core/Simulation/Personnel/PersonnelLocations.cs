using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Administrative affiliation follows current location; service place is not physical presence.</summary>
internal static class PersonnelLocations
{
    internal static bool CanReceive(SettlementState place) => !place.IsDormant && !place.IsDestroyed &&
        place.CanHostPersons && place.Durability > 0 && place.Facility?.BuilderUnitId is null;

    // Detention belongs to the captor. It cannot identify an officer's former corps.
    internal static int? ReturnCorps(WorldMutation world, OfficerState person, int? preferred = null)
    {
        if (person.OwnerId is not int owner) return null;
        if (person.Status != OfficerStatus.Captive && world.Forces[owner].LeaderId != person.Id &&
            (preferred ?? Corps(world, person)) is int id &&
            world.Corps.TryGetValue(id, out var corps) && corps.OwnerId == owner) return id;
        return world.Corps.Values.SingleOrDefault(c => c.OwnerId == owner && c.IsRoot)?.Id;
    }

    internal static SettlementState? ReturnHome(WorldMutation world, int owner, int? preferredCorps,
        Func<SettlementState, bool> eligible, Func<SettlementState, long> distance, int? preferredPlace = null)
    {
        int? root = world.Corps.Values.SingleOrDefault(c => c.OwnerId == owner && c.IsRoot)?.Id;
        return world.Settlements.Values.Where(s => s.OwnerId == owner && CanReceive(s) && eligible(s))
            .OrderByDescending(s => (s.CorpsId ?? root) == (preferredCorps ?? root))
            .ThenByDescending(s => s.Id == preferredPlace)
            .ThenBy(distance).ThenBy(s => s.Id).FirstOrDefault();
    }

    internal static WorldPosition Position(WorldMutation world, PersonnelRulebook places, int id) =>
        world.Settlements.TryGetValue(id, out var settlement) && settlement.Facility is { } facility
            ? facility.Position : places.Places[id].Position;

    internal static PersonnelRoute Route(WorldMutation world, PersonnelRulebook places, int origin, int destination,
        WorldPosition? fieldDestination = null) => new(Position(world, places, origin),
            fieldDestination ?? Position(world, places, destination), fieldDestination is not null);

    internal static int? Corps(IWorldQuery world, OfficerState person) => person.Status == OfficerStatus.Captive ? null :
        person.UnitId is int unit ? world.Units[unit].CorpsId :
        person.SettlementId is int home ? world.Settlements[home].CorpsId : null;

    internal static int? ServicePlace(WorldMutation world, OfficerState person) => person.UnitId is int unit
        ? world.Units[unit].ServicePlaceId : person.SettlementId;

    // An escorted captive is contacted through the service post. Only a serving target is visited in the field.
    internal static int? PersonDestination(WorldMutation world, OfficerState person, MilitaryRulebook? military, out UnitState? fieldUnit)
    {
        fieldUnit = null;
        if (person.UnitId is not int id) return person.SettlementId ?? person.RegionId;
        if (!world.Units.TryGetValue(id, out var unit)) return null;
        if (person.Status == OfficerStatus.Captive) return unit.ServicePlaceId;
        fieldUnit = unit;
        return military?.RegionAt(unit.Position);
    }

    /// <summary>Captures a validated person's destination at resolution without rescheduling the outbound mission.</summary>
    internal static PersistentTask AtPerson(WorldMutation world, PersistentTask task, OfficerState person, SimulationRules rules)
    {
        int place = PersonDestination(world, person, rules.Military, out var unit)!.Value;
        return AtDestination(task, place, unit?.Position ?? Position(world, rules.Personnel, place), unit is not null);
    }

    internal static PersistentTask AtUnit(PersistentTask task, UnitState target, PersonnelRulebook places, MilitaryRulebook? military)
    {
        int place = military?.RegionAt(target.Position) is int region && places.Places.ContainsKey(region)
            ? region : task.Journey!.DestinationPlaceId;
        return AtDestination(task, place, target.Position, true);
    }

    internal static PersistentTask AtDestination(PersistentTask task, int place, WorldPosition position, bool field)
    {
        var journey = task.Journey!;
        if (journey.DestinationPlaceId == place && journey.Route.Destination == position && journey.Route.FieldDestination == field)
            return task;
        return task with { Journey = journey with
        {
            DestinationPlaceId = place,
            Route = journey.Route with { Destination = position, FieldDestination = field }
        } };
    }

    internal static SettlementState TaskHome(IWorldQuery world, PersistentTask task) =>
        world.Settlements[world.Officers[task.OfficerId].SettlementId!.Value];
}
