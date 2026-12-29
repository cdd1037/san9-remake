using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Command contact is separate from player intent and from combat's latched engagement state.</summary>
internal static class MilitaryContacts
{
    internal static MilitaryOrder Attack(MapObjectReference target) => target.IsSettlement
        ? new(MilitaryOrderKind.AttackSettlement, null, target.Id)
        : new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = target.Id };

    internal static bool Valid(IWorldQuery world, UnitState unit, MapObjectReference target, MilitaryRulebook rules) =>
        MilitaryCombat.ValidTarget(world, unit.OwnerId, Attack(target), rules.Formation(unit), rules);

    internal static bool IsPassingAttack(IWorldQuery world, UnitState unit) =>
        unit.ContactTarget is { IsSettlement: false } contact && contact.Id != unit.CommandOrder?.UnitId &&
        world.Units.TryGetValue(contact.Id, out var target) && target.AutonomousReturn;

    internal static bool HasAttack(IWorldQuery world, UnitState unit, MilitaryRulebook rules) =>
        unit.ContactTarget is not null || MilitaryEngagements.FindTarget(world, unit, rules) is not null;

    internal static void StartPassingAttack(WorldMutation world, UnitState unit, UnitState target) =>
        world.Replace(unit with { ContactTarget = new(target.Id, false), Lookahead = null });

    internal static bool CanStrike(IWorldQuery world, UnitState unit, UnitState other, MilitaryRulebook rules,
        bool adjacentOnly = false)
    {
        if (!MilitaryCombat.CanInitiate(unit)) return false;
        var order = Attack(new(other.Id, false));
        if (!MilitaryCombat.ValidTarget(world, unit.OwnerId, order, rules.Formation(unit), rules)) return false;
        int range = MilitaryCombat.UnitRange(world, unit, order, rules);
        return range > 0 && MilitaryCombat.Area(unit, rules).IntersectsExpanded(MilitaryCombat.Area(other, rules),
            adjacentOnly ? 1 : range);
    }

    internal static void TryContactRetreatingBlocker(WorldMutation world, UnitState unit, UnitState blocker, MilitaryRulebook rules)
    {
        if (!blocker.AutonomousReturn || !unit.Policies.AttackApproachingEnemies || !MilitaryPolicies.CanRespond(unit, rules) ||
            !MilitaryDiplomacy.ApproachEnemy(world, unit, blocker.OwnerId) ||
            HasAttack(world, unit, rules) || !CanStrike(world, unit, blocker, rules, adjacentOnly: true)) return;
        StartPassingAttack(world, unit, blocker);
    }

    internal static UnitState AfterMovement(IWorldQuery world, UnitState unit, MapOccupancy? collision, MilitaryRulebook rules)
    {
        if (unit.HasForcedReturn) return unit;
        bool InRange(MilitaryOrder order) => MilitaryCombat.ValidTarget(world, unit.OwnerId, order, rules.Formation(unit), rules) &&
            MilitaryCombat.Area(unit, rules).IntersectsExpanded(MilitaryCombat.TargetArea(world, order, rules),
                MilitaryCombat.UnitRange(world, unit, order, rules));
        MapObjectReference? target = unit.ContactTarget is { } existing && InRange(Attack(existing)) ? existing : null;
        if (unit.CommandOrder is { IsAttack: true } intended && InRange(intended))
            target = new(intended.UnitId ?? intended.SettlementId!.Value, intended.UnitId is null);
        else if (target is null && collision?.Object is { IsSettlement: true } hit &&
            world.Settlements.TryGetValue(hit.Id, out var place) && !place.IsDestroyed && place.Facility?.BuilderUnitId is null &&
            (MilitaryDiplomacy.Work(world, place.Id, rules) || place.OwnerId is null ||
                MilitaryDiplomacy.AutomaticEnemy(world, unit.OwnerId, place.OwnerId)) && Valid(world, unit, hit, rules)) target = hit;
        return target != unit.ContactTarget ? unit with { ContactTarget = target, Lookahead = null } : unit;
    }
}
