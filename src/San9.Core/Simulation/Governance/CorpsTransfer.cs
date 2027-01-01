using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public readonly record struct CorpsAssignment(int Id, int CorpsId);
public sealed record CorpsAssignmentsChangedEvent(GameClock Clock, ImmutableArray<CorpsAssignment> Places,
    ImmutableArray<CorpsAssignment> Units) : DomainEvent;

/// <summary>Projects same-force changes before applying them, then settles each affected corps once.</summary>
internal sealed class CorpsTransfer(CorpsState root)
{
    private readonly Dictionary<int, int> places = [];
    private readonly Dictionary<int, int> units = [];
    private readonly SortedSet<int> affected = [];

    internal void Leaving(int? corpsId)
    {
        if (corpsId is int id && id != root.Id) affected.Add(id);
    }

    private void Assign(SettlementState place, int destination)
    {
        Leaving(place.CorpsId);
        places.Add(place.Id, destination);
    }

    private void Assign(UnitState unit, int destination)
    {
        Leaving(unit.CorpsId);
        units.Add(unit.Id, destination);
    }

    internal void Reorganize(WorldMutation world, CorpsTerritoryPlan territory, int childId)
    {
        foreach (int id in territory.Added) Assign(world.Settlements[id], childId);
        foreach (int id in territory.Removed) Assign(world.Settlements[id], root.Id);
        foreach (var unit in world.Units.Values)
            if (unit.OwnerId == root.OwnerId && territory.Transfers(unit))
                Assign(unit, places[unit.ServicePlaceId!.Value]);
        // The command appoints its own governor after all assignments.
        affected.Remove(childId);
    }

    internal void ClaimRulerPlace(WorldMutation world, SettlementState home, int? arrivingUnit = null)
    {
        if (PlaceCorps(home) == root.Id) return;
        Assign(home, root.Id);
        foreach (var unit in world.Units.Values)
            if (unit.Id != arrivingUnit && unit.OwnerId == root.OwnerId && unit.ServicePlaceId == home.Id &&
                (unit.IsEmbedded || unit.IsPersonnel || unit.EffectiveOrder is not null ||
                 unit.EffectiveOrderClass == UnitOrderClass.Military))
                Assign(unit, root.Id);
    }

    internal int PlaceCorps(SettlementState place) => places.GetValueOrDefault(place.Id, place.CorpsId ?? root.Id);

    internal CommandRejection CheckMergers(WorldMutation world, Func<OfficerState, bool> relocating,
        SettlementState destination, uint incomingMoney = 0, uint incomingFood = 0)
    {
        if (affected.Count == 0) return CommandRejection.None;
        int PersonCorps(OfficerState person) => relocating(person) ? PlaceCorps(destination) :
            person.UnitId is int unit ? units.GetValueOrDefault(unit, world.Units[unit].CorpsId ?? root.Id) :
            person.SettlementId is int home ? PlaceCorps(world.Settlements[home]) : root.Id;
        ulong money = ResourceAccounts.Project(root.Treasury.Money, incomingMoney);
        ulong food = ResourceAccounts.Project(root.Treasury.Food, incomingFood);
        foreach (int id in affected)
        {
            var corps = world.Corps[id];
            if (world.OwnedOfficers(root.OwnerId).Any(p => GovernanceMaintenance.EligibleMember(world, corps, p) && PersonCorps(p) == id) &&
                world.Settlements.Values.Any(s => s.OwnerId == root.OwnerId && s.Kind == SettlementKind.City && PlaceCorps(s) == id))
                continue;
            money += corps.Treasury.Money;
            food += corps.Treasury.Food;
        }
        return money > uint.MaxValue || food > uint.MaxValue ? CommandRejection.ResourceOverflow : CommandRejection.None;
    }

    internal void Apply(WorldMutation world, List<DomainEvent> events)
    {
        if (places.Count == 0 && units.Count == 0) return;
        static ImmutableArray<CorpsAssignment> Assignments(Dictionary<int, int> changes) =>
            changes.OrderBy(p => p.Key).Select(p => new CorpsAssignment(p.Key, p.Value)).ToImmutableArray();

        foreach (var (id, corps) in places) world.Replace(world.Settlements[id] with { CorpsId = corps });
        foreach (var (id, corps) in units) world.Replace(world.Units[id] with { CorpsId = corps });
        events.Add(new CorpsAssignmentsChangedEvent(world.Clock, Assignments(places), Assignments(units)));
    }

    internal CommandRejection Repair(WorldMutation world, GovernanceRulebook rules, List<DomainEvent> events)
    {
        foreach (int id in affected)
        {
            var rejection = GovernanceMaintenance.RepairCorps(world, id, rules, events);
            if (rejection != CommandRejection.None) return rejection;
        }
        return CommandRejection.None;
    }
}
