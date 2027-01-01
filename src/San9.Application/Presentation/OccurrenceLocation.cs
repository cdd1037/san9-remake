using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal static class OccurrenceLocation
{
    // The death fact fixes the location. Its owner and chain of command come from this instant.
    internal static (bool Ruler, int? Captor, int? Corps) Death(WorldSnapshot world, OfficerDiedEvent fact)
    {
        bool ruler = fact.PreviousStatus == OfficerStatus.Ruler || world.Forces.Any(f =>
            !f.IsEliminated && f.Id == fact.PreviousForceId && f.LeaderId == fact.OfficerId);
        int? owner = null, corps = null;
        if (fact.PreviousSettlementId is int home)
        {
            var place = world.Settlements.Single(s => s.Id == home);
            (owner, corps) = (place.OwnerId, place.CorpsId);
        }
        else if (fact.PreviousUnitId is int field && world.Units.FirstOrDefault(u => u.Id == field) is { } unit)
            (owner, corps) = (unit.OwnerId, unit.CorpsId);
        return (ruler, fact.PreviousStatus == OfficerStatus.Captive ? owner : null,
            owner == fact.PreviousForceId ? corps : null);
    }

    internal static MapCell? UnitLocation(PresentationOccurrence entry, int unit)
    {
        var events = entry.Events;
        for (int i = entry.Index; i >= 0; i--)
        {
            if (events[i] is UnitTerminatedEvent ended && ended.UnitId == unit && ended.Target.Position is { } last)
                return MapCoordinates.Cell(last);
            if (events[i] is UnitAbsorbedEvent arrived && arrived.UnitId == unit && arrived.Source.Position is { } position)
                return MapCoordinates.Cell(position);
            if (events[i] is UnitMovedEvent moved && moved.UnitId == unit) return MapCoordinates.Cell(moved.To);
            if (events[i] is UnitDisplacedEvent displaced && displaced.UnitId == unit) return MapCoordinates.Cell(displaced.To);
            if (events[i] is UnitPlacementEvent placement && placement.UnitId == unit) return placement.Result.Cell;
        }
        return entry.Before.World.Units.FirstOrDefault(u => u.Id == unit)?.Cell;
    }
}
