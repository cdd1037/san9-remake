using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Repairs service attachments independently of a journey's historical origin and current target.</summary>
internal static class SettlementTasks
{
    // Only a place targeted by the command can invalidate it. A route endpoint can be historical.
    private static int? TargetPlace(PersistentTask task)
    {
        if (task.Journey is not { } journey) return task.OriginSettlementId;
        if (DiplomacyJourney.IsDiplomatic(task)) return task.AttackRequest?.TargetSettlementId;
        if (journey.TargetOfficerId.HasValue || journey.UnitStrategy is not null || journey.Gossip is not null) return null;
        return journey.DestinationPlaceId;
    }

    internal static void LocationChanged(WorldMutation world, SettlementState previous, string reason, SimulationRules rules,
        List<DomainEvent> events)
    {
        int placeId = previous.Id;
        var place = world.Settlements[placeId];
        int? previousCorps = previous.CorpsId ?? (previous.OwnerId is int owner ? ResourceAccounts.Root(world, owner).Id : null);
        foreach (var task in world.Simulation.Tasks.Where(t => TargetPlace(t) == placeId ||
                world.Officers[t.OfficerId].SettlementId == placeId)
            .OrderBy(t => t.Sequence).ThenBy(t => t.Id).ToArray())
        {
            if (!world.Simulation.Tasks.Any(t => t.Id == task.Id)) continue;
            if (place.OwnerId == task.ForceId && !place.IsDestroyed && place.Durability > 0 &&
                task.AttackRequest?.TargetSettlementId != placeId) continue;
            if (task.Journey is not { } journey || TargetPlace(task) == placeId)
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
