using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class BattleRetreat
{
    internal static int CaptureParticipants(WorldMutation world, BattleSource defeated, int winner, MapOccupancy area, MilitaryRulebook military)
    {
        bool Targets(MilitaryOrder? order) => order is { IsAttack: true } &&
            (defeated.IsSettlement ? order.UnitId is null && order.SettlementId == defeated.Id : order.UnitId == defeated.Id);
        int count = world.Units.Values.Count(u => u.OwnerId == winner && !u.IsEmbedded && !u.IsPersonnel && u.Soldiers > 0 &&
            Targets(u.EffectiveOrder) && MilitaryCombat.Area(u, military).IntersectsExpanded(area, 5));
        if (!defeated.IsSettlement)
            count += world.Settlements.Values.Count(s => s.OwnerId == winner &&
                MilitaryEngagements.FacilityTarget(world, s, military)?.Id == defeated.Id &&
                new BattleSource(s.Id, true).Area(world, military).IntersectsExpanded(area, 5));
        return count;
    }

    internal static SettlementState? Destination(WorldMutation world, OfficerState person, WorldPosition origin,
        int? excluded, MilitaryRulebook military, bool citiesOnly = false, int? preferredCorps = null)
    {
        if (person.OwnerId is not int owner) return null;
        return PersonnelLocations.ReturnHome(world, owner, PersonnelLocations.ReturnCorps(world, person, preferredCorps),
            s => s.Id != excluded && (!citiesOnly || s.Kind == SettlementKind.City) && military.TryPlace(s, out _),
            s => MapCoordinates.Distance(origin, military.Place(s).Position));
    }

    internal static int Days(WorldPosition from, WorldPosition to) => checked((int)((MapCoordinates.Distance(from, to) + 29) / 30));
}
