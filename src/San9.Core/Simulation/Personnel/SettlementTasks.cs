using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Repairs service attachments independently of a journey's historical origin and current target.</summary>
internal static class SettlementTasks
{
    internal static void LocationChanged(WorldMutation world, SettlementState previous, string reason, SimulationRules rules,
        List<DomainEvent> events)
    {
        int placeId = previous.Id;
        var place = world.Settlements[placeId];
        int? previousCorps = previous.CorpsId ?? (previous.OwnerId is int owner ? ResourceAccounts.Root(world, owner).Id : null);
        foreach (var task in world.Simulation.Tasks.Where(t => t.OriginSettlementId == placeId ||
                t.Journey?.DestinationPlaceId == placeId || world.Officers[t.OfficerId].SettlementId == placeId)
            .OrderBy(t => t.Sequence).ThenBy(t => t.Id).ToArray())
        {
            if (!world.Simulation.Tasks.Any(t => t.Id == task.Id)) continue;
            if (place.OwnerId == task.ForceId && !place.IsDestroyed && place.Durability > 0) continue;
            // A person's former location is route history, not the identity of the target.
            if (task.Journey is not { } journey || (journey.TargetOfficerId is null && journey.DestinationPlaceId == placeId))
            {
                TaskCancellation.Apply(world, task, reason, events, preserveCargo: task.Journey is not null);
                if (task.Journey is not null) BattlePersonnel.ResumeReturn(world, task, rules, events,
                    world.Officers[task.OfficerId].SettlementId == placeId ? previousCorps : null);
                continue;
            }

            var person = world.Officers[task.OfficerId];
            if (!person.IsServing || person.SettlementId != placeId) continue;
            var home = PersonnelLocations.ReturnHome(world, task.ForceId,
                PersonnelLocations.ReturnCorps(world, person, previousCorps),
                s => rules.Personnel.Places.ContainsKey(s.Id),
                s => MapCoordinates.Distance(journey.Route.Origin, PersonnelLocations.Position(world, rules.Personnel, s.Id)),
                journey.DestinationPlaceId);
            if (home is not null)
                world.Replace(person with { SettlementId = home.Id, IsCommander = false });
            else
                BattlePersonnel.DisplaceAtPlace(world, person.Id, placeId, rules.Personnel, events);
        }
    }
}
