using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>City-based territory changes shared by command execution and preparation.</summary>
public sealed record CorpsTerritoryPlan(int? CorpsId, int? RulerPlaceId, ImmutableHashSet<int> Added, ImmutableHashSet<int> Removed,
    ImmutableHashSet<int> Assigned)
{
    public bool Transfers(int placeId) => Added.Contains(placeId) || Removed.Contains(placeId);

    public static bool CanAssignCity(SettlementState city, CorpsState root, int? childId, int? rulerPlaceId) =>
        city.OwnerId == root.OwnerId && city.Kind == SettlementKind.City && IsAssignable(city) &&
        city.Id != rulerPlaceId && (root.Includes(city.CorpsId) || city.CorpsId == childId);

    private static bool IsAssignable(SettlementState place) => !place.IsDormant && !place.IsDestroyed &&
        place.CanHostPersons && place.Facility?.BuilderUnitId is null;

    public bool Transfers(UnitState unit) =>
        unit.ServicePlaceId is int home && Transfers(home) && unit.FollowsServicePlace(CorpsId is null);

    public bool Assigns(UnitState unit) => Transfers(unit)
        ? Added.Contains(unit.ServicePlaceId!.Value) : CorpsId is not null && unit.CorpsId == CorpsId;

    // Service determines membership even during a mission. A field officer must also end up in this corps.
    public IEnumerable<OfficerState> GovernorCandidates(ForceState force, IEnumerable<OfficerState> officers,
        IReadOnlyDictionary<int, UnitState> units)
    {
        foreach (var person in officers)
        {
            if (person.IsDormant || !person.IsServing || person.OwnerId != force.Id || person.Id == force.LeaderId ||
                person.Status == OfficerStatus.Ruler) continue;
            var unit = person.UnitId is int id ? units[id] : null;
            int? home = unit is null ? person.SettlementId : unit.ServicePlaceId;
            if (home is int place && place != RulerPlaceId && Assigned.Contains(place) &&
                (unit is null || Assigns(unit))) yield return person;
        }
    }

    public static CorpsTerritoryPlan ForCities(IEnumerable<SettlementState> settlements,
        IReadOnlyDictionary<int, int> regionCities, int forceId, int? corpsId,
        IEnumerable<int> cityIds, int? rulerPlaceId)
    {
        var owned = settlements.Where(s => s.OwnerId == forceId && IsAssignable(s)).ToArray();
        var selected = cityIds.ToHashSet();
        var current = owned.Where(s => corpsId is not null && s.CorpsId == corpsId && s.Kind == SettlementKind.City)
            .Select(s => s.Id).ToHashSet();
        var addedCities = selected.Except(current).ToHashSet();
        var removedCities = current.Except(selected).ToHashSet();
        bool BelongsTo(SettlementState place, HashSet<int> cities) => cities.Contains(place.Id) ||
            regionCities.TryGetValue(place.Id, out int city) && cities.Contains(city);
        var added = owned.Where(s => s.Id != rulerPlaceId && BelongsTo(s, addedCities))
            .Select(s => s.Id).ToImmutableHashSet();
        var removed = owned.Where(s => s.Id != rulerPlaceId && BelongsTo(s, removedCities))
            .Select(s => s.Id).ToImmutableHashSet();
        var assigned = owned.Where(s => corpsId is not null && s.CorpsId == corpsId && !removed.Contains(s.Id))
            .Select(s => s.Id).Concat(added).ToImmutableHashSet();
        return new(corpsId, rulerPlaceId, added, removed, assigned);
    }
}
