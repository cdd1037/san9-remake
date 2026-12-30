using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class WithdrawalPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, SiegeAssessment sieges, DefenseAssignments defenses, OffensiveStrategy strategy,
    CampaignRouteReview routes)
{
    private readonly HashSet<int> _recalled = [];
    private readonly HashSet<(int UnitId, int HomeId)> _attempted = [];

    private SettlementState? RetreatBuildingTarget(UnitState unit)
    {
        SettlementState? Building(MilitaryOrder? order) => order?.SettlementId is int id &&
            forces.GetSettlement(id) is { IsDestroyed: false, IsDormant: false } place ? place : null;
        return Building(navigation.ProjectedOrder(unit)) ?? Building(unit.Order);
    }

    private bool BarbarianRecall(UnitState unit)
    {
        if (unit.Order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement)) return false;
        var target = RetreatBuildingTarget(unit);
        if (target is not null)
            return target.Kind == SettlementKind.City && target.Soldiers < 10000 &&
                !forces.World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == target.OwnerId);
        return unit.Order?.UnitId is not int targetUnit || forces.GetUnit(targetUnit) is not { Soldiers: > 0 };
    }

    internal void Retreat()
    {
        bool assisted = orders.Context.ControllerId == CorpsControl.ControllerId(forces.CorpsId) &&
            AiPermissions.PlayerForce(forces.World, forces.Owner);
        var eligible = forces.Recallable(assisted).ToArray();
        if (eligible.Length == 0) return;
        if (forces.Force.IsBarbarian)
        {
            foreach (var home in forces.Places.Where(forces.Fortified))
                foreach (var unit in eligible)
                {
                    if (!orders.More) return;
                    if (!_recalled.Contains(unit.Id) && BarbarianRecall(unit) && navigation.UnitTo(unit, home.Id) is not null)
                        Recall(unit, home.Id);
                }
            return;
        }

        // A returning column can only fill one shortage. Consider the earliest losses first,
        // then read the current balance after each accepted change of orders.
        var threatened = forces.Places.Where(h => forces.CanReinforce(h, forces.Force) &&
            battlefield.Pressure(h.Id).Length > 0)
            .OrderBy(h => sieges.Forecast(h).FallDays).ThenBy(h => h.Id).ToArray();
        foreach (var home in threatened)
        {
            if (!orders.More) break;
            var attackers = battlefield.Pressure(home.Id);
            if (sieges.Withdrawing(home) || sieges.Forecast(home) is { Breach: true, WallDays: <= 3 }) continue;
            if (sieges.EmergencyReturn(home, attackers, eligible) is { } defender) Recall(defender, home.Id);
            if (!orders.More || defenses.RecallNeedAt(home) is not { } need) continue;
            foreach (var candidate in Reinforcements(eligible, need))
            {
                if (!orders.More || candidate.Days > need.Deadline) break;
                if (candidate.Unit.Soldiers + (long)candidate.Unit.Wounded > need.Space ||
                    !Recall(candidate.Unit, home.Id, candidate.MarchRetreat)) continue;
                if (!orders.More || defenses.RecallNeedAt(home) is not { } remaining) break;
                need = remaining;
            }
        }
        if (orders.More) EndDistantPursuits(eligible);
        if (orders.More) ReviewAttacks(eligible);
        if (orders.Submitted > 0 && !orders.Campaigns.IsEmpty)
            orders.Campaigns = [.. orders.Campaigns.Select(c => c.Underway ? c.FollowOrders(forces.World, forces.Corps) : c).OfType<Campaign>()];
    }

    private bool Protecting(UnitState unit) =>
        unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } order &&
        forces.GetUnit(id) is { } enemy && forces.DeploymentCandidate(enemy) &&
        navigation.ProjectedOrder(enemy) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int place } &&
        forces.GetSettlement(place)?.OwnerId == forces.Owner && navigation.ArrivesWithin(unit, order, ResponseDays);

    private IEnumerable<(UnitState Unit, int Days, bool MarchRetreat)> Reinforcements(
        UnitState[] eligible, ReliefNeed need)
    {
        var options = new List<(UnitState Unit, int Days, bool MarchRetreat)>();
        foreach (var unit in eligible)
        {
            if (_recalled.Contains(unit.Id) || unit.Order?.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport ||
                RetreatBuildingTarget(unit)?.Id == need.Place.Id || Protecting(unit)) continue;
            int? days = ReturnDays(unit);
            if (unit.Order?.Kind == MilitaryOrderKind.AttackSettlement &&
                navigation.OrderQuery.ChangedRetreatFormation(unit.Id, automatic: true) is { } march &&
                ReturnDays(march) is int faster && (days is null || faster < days))
                options.Add((unit, faster, true));
            else if (days is int eta) options.Add((unit, eta, false));
        }
        return options.OrderBy(c => c.Days).ThenByDescending(c => c.Unit.ServicePlaceId == need.Place.Id)
            .ThenByDescending(c => Math.Min(c.Unit.Soldiers, need.Shortage)).ThenBy(c => c.Unit.Id);

        int? ReturnDays(UnitState unit)
        {
            var travel = forces.Rules.Travel(unit);
            if (travel.OptimisticDays(travel.AreaAt(unit.Position), forces.Rules.SettlementArea(need.Place)) > need.Deadline ||
                navigation.UnitTo(unit, need.Place.Id) is not { HostileBuilding: false, Obstacle: false } route ||
                route.Days > need.Deadline) return null;
            return route.Days;
        }
    }

    private void EndDistantPursuits(UnitState[] eligible)
    {
        MilitaryEngagementSnapshot? engagements = null;
        foreach (var unit in eligible)
        {
            if (!orders.More) return;
            if (_recalled.Contains(unit.Id) || unit.ServicePlaceId is not int id ||
                forces.GetSettlement(id) is not { } home || !forces.Direct(home) || !CanReceive(home) || !forces.Fortified(home) ||
                unit.Order?.UnitId is not int target || forces.GetUnit(target) is not { IsEmbedded: false } ||
                Protecting(unit) || sieges.Withdrawing(home) ||
                (engagements ??= MilitaryEngagementQuery.Capture(forces.World, forces.Rules)).Units.Contains(unit.Id)) continue;
            if (navigation.UnitTo(unit, id) is { Days: >= ReinforcementWindow }) Recall(unit, id);
        }
    }

    private void ReviewAttacks(UnitState[] eligible)
    {
        var attacks = new SortedDictionary<int, List<int>>();
        foreach (var unit in eligible.OrderBy(u => u.Id))
        {
            if (!orders.More) break;
            if (_recalled.Contains(unit.Id) || unit.CommandedThisXun || unit.DepartureDaysRemaining > 0 ||
                unit.Order is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } order ||
                unit.EffectiveOrder != order || forces.GetSettlement(id) is not { } target ||
                !forces.Target(target) || battlefield.Coalition(target)) continue;

            if (unit.ContactTarget is null && !unit.ActiveEngagement && !unit.PassiveEngagement &&
                orders.Campaigns.FirstOrDefault(c => c.Underway && c.TargetId == id && c.OpponentId == target.OwnerId) is { } operation &&
                routes.Reconsider(unit, order, target, operation, Withdraw)) continue;
            if (target.OwnerId is null || target.Morale < 20 || target.Durability <= target.MaxDurability / 5) continue;

            if (!attacks.TryGetValue(id, out var columns)) attacks.Add(id, columns = []);
            columns.Add(unit.Id);
        }

        foreach (var (id, columns) in attacks)
        {
            if (!orders.More) break;
            var target = forces.GetSettlement(id)!;
            var review = new SiegeReview(forces, navigation, battlefield, sieges, target,
                sieges.GarrisonStrength(target), strategy.PolicyFor(target));
            review.Run(columns, orders, Withdraw);
        }
    }

    private bool Withdraw(UnitState unit, int target)
    {
        var retreat = navigation.OrderQuery.ChangedRetreatFormation(unit.Id, automatic: true) ?? unit;
        if (navigation.RetreatDestination(retreat, forces.CombatPolicies, CanWithdrawTo) is not int home ||
            !Recall(unit, home, marchRetreat: retreat.FormationId != unit.FormationId)) return false;
        if (!forces.World.Units.Any(u => forces.Direct(u) && Active(u) &&
            u.Order is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target))
            orders.AbandonedTargets = orders.AbandonedTargets.Add(target);
        return true;

        bool CanWithdrawTo(SettlementState place, Route route) =>
            !_attempted.Contains((unit.Id, place.Id)) && !sieges.Withdrawing(place) &&
            (battlefield.Pressure(place.Id).Length == 0 ||
                sieges.Forecast(place).FallDays > Math.Min(route.Days, ReinforcementWindow));
    }

    private bool Recall(UnitState unit, int home, bool marchRetreat = false)
    {
        if (_recalled.Contains(unit.Id) || !_attempted.Add((unit.Id, home))) return false;
        if (!orders.Redirect(unit.Id, new(MilitaryOrderKind.Return, null, home), forces.CombatPolicies, marchRetreat)) return false;
        _recalled.Add(unit.Id);
        return true;
    }
}
