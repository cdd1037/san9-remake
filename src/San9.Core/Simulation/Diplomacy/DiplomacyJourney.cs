using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class DiplomacyJourney
{
    internal static int? TargetForce(PersistentTask task) => task.Gift?.TargetForceId ?? task.PrisonerReturn?.TargetForceId ??
        task.AttackRequest?.TargetForceId ?? task.Surrender?.TargetForceId;

    internal static bool IsDiplomatic(PersistentTask task) => TargetForce(task).HasValue;

    internal static bool TryRulerDestination(WorldMutation world, int target, SimulationRules rules,
        out int placeId, out WorldPosition? position)
    {
        position = null;
        placeId = -1;
        if (!world.Forces.TryGetValue(target, out var force) || force.LeaderId is not int leader ||
            !world.Officers.TryGetValue(leader, out var ruler)) return false;
        if (ruler.SettlementId is int home && world.Settlements.TryGetValue(home, out var place) &&
            place.CanHostPersons && place.Durability > 0 && rules.Personnel.Places.ContainsKey(home))
        { placeId = home; return true; }
        if (ruler.UnitId is int unitId && world.Units.TryGetValue(unitId, out var unit) &&
            rules.Military?.RegionAt(unit.Position) is int region && rules.Personnel.Places.ContainsKey(region))
        { placeId = region; position = unit.Position; return true; }
        return false;
    }

    internal static PersistentTask AtRuler(WorldMutation world, PersistentTask task, int target, SimulationRules rules) =>
        TryRulerDestination(world, target, rules, out int place, out var field)
            ? PersonnelLocations.AtDestination(task, place, field ?? PersonnelLocations.Position(world, rules.Personnel, place), field.HasValue)
            : task;

    internal static bool HasValidSchedule(PersistentTask task) =>
        task.Started.IsXunBoundary && task.Due.IsXunBoundary && task.Due.DayNumber > task.Started.DayNumber;
}
