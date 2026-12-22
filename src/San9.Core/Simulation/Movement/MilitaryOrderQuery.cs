using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Snapshot target eligibility shared with final order validation; never executes a command.</summary>
public sealed class MilitaryOrderQuery(WorldSnapshot snapshot, MilitaryRulebook rules)
{
    private readonly WorldQuery world = new(snapshot);

    public UnitState? ChangedRetreatFormation(int unitId, bool automatic)
    {
        if (!world.Units.TryGetValue(unitId, out var unit)) return null;
        var projected = RetreatFormation.Project(world, rules, unit, automatic);
        return projected.FormationId == unit.FormationId ? null : projected;
    }

    public AttackWarning AttackWarnings(int forceId, MilitaryOrder order) => MilitaryDiplomacy.Warning(world, forceId, order, rules);

    /// <summary>Current effective attack can hit the garrison from outside its reply range.</summary>
    public bool IsUnansweredSiege(int unitId, int settlementId)
    {
        var target = new BattleSource(settlementId, true);
        return world.Units.TryGetValue(unitId, out var unit) &&
            MilitaryEngagements.FindTarget(world, unit, rules) == target &&
            !MilitaryDiplomacy.Work(world, settlementId, rules) &&
            !MilitaryCombat.CanReply(world, target, new(unitId, false), rules);
    }

    public bool CanAssign(int unitId, MilitaryOrder order) => world.Units.TryGetValue(unitId, out var unit) &&
        !unit.IsEmbedded && !unit.IsPersonnel && unit.Soldiers > 0 && unit.FormationId is int formation &&
        rules.Formations.TryGetValue(formation, out var definition) && order.Kind != MilitaryOrderKind.Construct &&
        MilitaryMovement.ValidOrder(world, unit.OwnerId, order, definition, rules, unit.NavalFormationId, unit.Soldiers);
}
