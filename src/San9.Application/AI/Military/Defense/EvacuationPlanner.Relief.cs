using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed partial class EvacuationPlanner
{
    private void RedirectRelief()
    {
        var sites = sieges.EvacuatingSites;
        if (sites.Count == 0) return;

        var policies = forces.Policies(fallback: true);
        var pending = forces.Recallable(AiPermissions.PlayerForce(forces.World, forces.Owner))
            .Where(u => NeedsDiversion(u, sites))
            .OrderBy(u => u.Order!.Kind == MilitaryOrderKind.AttackUnit).ThenBy(u => u.Id);
        foreach (var unit in pending)
        {
            if (!orders.More) break;
            var mission = unit.Order!;
            if (navigation.RetreatDestination(unit, policies, (place, route) =>
                !route.HostileRegion && !sites.Contains(place.Id) && place.ConfusionDaysRemaining == 0 &&
                battlefield.FreeCapacity(place) >= (long)unit.Soldiers + unit.Wounded &&
                battlefield.Pressure(place.Id, forces.Advanced).Length == 0 && !battlefield.IsAttackDestination(place.Id))
                is not int destination) continue;
            var next = mission.Kind == MilitaryOrderKind.Transport ? mission with { SettlementId = destination }
                : new MilitaryOrder(MilitaryOrderKind.Return, null, destination);
            orders.Redirect(unit.Id, next, policies);
        }
    }

    // A temporary engagement can hide the destination of a convoy or returning unit.
    private bool NeedsDiversion(UnitState unit, IReadOnlySet<int> sites) => unit.Order switch
    {
        { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int home } => sites.Contains(home),
        { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } => forces.GetUnit(id) is { } enemy &&
            enemy.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int objective } &&
            sites.Contains(objective) && !CanCover(unit, enemy),
        _ => false
    };

    private bool CanCover(UnitState unit, UnitState enemy)
    {
        if (unit.EffectiveOrder?.UnitId != enemy.Id || !Active(enemy) ||
            unit.CommanderId is not int id || forces.GetOfficer(id) is not { } leader ||
            UnitPolicyDecisions.Retreat(true, leader.Personality, unit.Morale, unit.Soldiers, enemy.Soldiers) ||
            forces.Rules.CombatFormation(unit) is not { } defense ||
            forces.Rules.CombatFormation(enemy) is not { } offense) return false;
        bool engaged = unit.ContactTarget is { IsSettlement: false } hit && hit.Id == enemy.Id ||
            enemy.ContactTarget is { IsSettlement: false } counter && counter.Id == unit.Id;
        return engaged && CombatMath.TroopDamage(sieges.FieldStrength(enemy), sieges.FieldStrength(unit),
            offense, defense, false, 0) < unit.Soldiers;
    }
}
