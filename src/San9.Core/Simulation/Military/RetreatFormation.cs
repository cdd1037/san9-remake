using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>One-way change of land formation on withdrawal. Never grants a field refit or a new vessel.</summary>
internal static class RetreatFormation
{
    internal static UnitState Project(IWorldQuery world, MilitaryRulebook rules, UnitState unit, bool automatic)
    {
        if (rules.RetreatFormation is not { } rule || unit.FormationId is not int id ||
            id == rule.MarchId || automatic && !rule.AutomaticFrom.Contains(id) ||
            unit.IsEmbedded || unit.IsPersonnel || !unit.CanReceiveOrders || unit.Soldiers == 0 ||
            rules.IsFixedFormation(id) || id == rules.UnformedFormationId ||
            !rules.CanSelectFormation(world.Forces[unit.OwnerId], rule.MarchId) ||
            !rules.ValidUnitFormations(rule.MarchId, unit.NavalFormationId)) return unit;

        var current = rules.Formations[id];
        var march = rules.Formations[rule.MarchId];
        // Keep existing contacts and overlaps legal without moving the unit or enlarging its footprint.
        if (current.TravelMode != TravelMode.Land || march.TravelMode != TravelMode.Land ||
            current.Combat is null || march.Combat is null ||
            march.Id == rules.UnformedFormationId || march.MovementBudget <= 0 || march.DeploymentCost != 0 ||
            march.FootprintFor(unit.Soldiers) != current.FootprintFor(unit.Soldiers) ||
            unit.Soldiers > march.SoldierCapacity || unit.MemberPositions.Count > march.Positions.Length ||
            march.RequiredTacticId is int tactic && !MilitaryTactics.HasTactic(world, unit.OwnerId,
                world.ServingUnitMembers(unit.Id).Select(p => p.Id), tactic, rule.Treasures)) return unit;

        var travel = rules.Travel(march.Id, unit.NavalFormationId, unit.Soldiers);
        if (travel.Map.PassageCost(unit.Position, travel.Shape, travel.Mode, []) is null) return unit;

        return unit with { FormationId = march.Id, MemberPositions = Reassign(unit, march), Lookahead = null, MovementRemainder = 0 };
    }

    private static ImmutableDictionary<int, FormationPosition> Reassign(UnitState unit, FormationRule march)
    {
        var members = unit.MemberPositions.OrderBy(p => p.Value.Rank).ThenBy(p => p.Value.Column).ThenBy(p => p.Key).ToArray();
        // A partially staffed column should not pull a rear officer to the front just to fill a vacancy.
        var slots = march.Positions.ToList();
        var positions = ImmutableDictionary.CreateBuilder<int, FormationPosition>();
        foreach (var (officer, previous) in members)
        {
            int index = slots.FindIndex(p => p.Rank == previous.Rank);
            if (index < 0) continue;
            positions.Add(officer, slots[index]);
            slots.RemoveAt(index);
        }
        int next = 0;
        foreach (var (officer, _) in members)
            if (!positions.ContainsKey(officer)) positions.Add(officer, slots[next++]);
        return positions.ToImmutable();
    }

    internal static void Apply(WorldMutation world, UnitState projected, List<DomainEvent> events)
    {
        var unit = world.Units[projected.Id];
        if (unit.FormationId == projected.FormationId) return;
        world.Replace(unit with { FormationId = projected.FormationId, MemberPositions = projected.MemberPositions });
        events.Add(new UnitReformedEvent(world.Clock, unit.Id, unit.FormationId!.Value, projected.FormationId!.Value,
            projected.MemberPositions.Keys.Order().ToImmutableArray(), unit.NavalFormationId, unit.NavalFormationId));
    }
}
