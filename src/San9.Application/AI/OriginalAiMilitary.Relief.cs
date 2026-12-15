using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed record ReliefNeed(SettlementState Place, long Shortage, long Space, bool Urgent);

    private ReliefNeed? NeedAt(SettlementState place)
    {
        if (!Fortified(place) && !(rules.TryPlace(place, out var p) && p.FacilityTypeId is int type &&
            rules.Facilities[type].IsHarbor && Policy.HarborReliefTacticId is int tactic &&
            Force.ProvidedTactics.Contains(tactic))) return null;
        var attackers = Pressure(place.Id, Advanced);
        if (attackers.Length == 0 || attackers.Sum(u => (long)u.Soldiers) <= place.Soldiers || Withdrawing(place)) return null;
        long space = FreeCapacity(place);
        if (space <= 0) return null;
        var risk = Forecast(place);
        if (risk.Total <= place.Soldiers) return null;
        if (risk.Incoming > place.Soldiers)
        {
            long shortage = risk.Incoming - ReliefDefense(place, risk.ReliefDeadline, attackers,
                Math.Max(0, risk.Incoming - GarrisonFloor(place, risk.Exposure)));
            if (shortage > 0) return new(place, shortage, space, true);
        }
        long gap = risk.Total - ReliefDefense(place, ResponseDays, attackers);
        return gap > 0 ? new(place, gap, space, false) : null;
    }

    private IEnumerable<DeployUnitCommand> Reinforcements(bool cross)
    {
        if (!Places.Any(s => s.ConfusionDaysRemaining == 0 && s.Soldiers > 1000 && People(s.Id).Length != 0))
            yield break;
        var priorities = World.Settlements.Where(s => s.OwnerId == Owner && (cross || Direct(s)) &&
                CanReceive(s) && s.ConfusionDaysRemaining == 0)
            .Select(NeedAt).OfType<ReliefNeed>().OrderByDescending(t => t.Urgent)
            .ThenByDescending(t => t.Place.Kind == SettlementKind.City).ThenByDescending(t => t.Shortage);
        foreach (var need in priorities)
        {
            var order = new MilitaryOrder(MilitaryOrderKind.Return, null, need.Place.Id);
            int deadline = need.Urgent ? Forecast(need.Place).ReliefDeadline : ResponseDays;
            var options = new List<(SettlementState Place, OfficerState Leader, uint Amount, int Days, bool Emergency, long Cost)>();
            foreach (var source in Places)
            {
                if (source.Id == need.Place.Id || source.ConfusionDaysRemaining > 0 || source.Soldiers <= 1000 ||
                    !Local(source.Id, need.Place.Id) || People(source.Id).Length == 0) continue;
                var incoming = Pressure(source.Id, Advanced);
                if (incoming.Length > 0 && Withdrawing(source)) continue;
                bool fortified = Fortified(source);
                long usable = source.Soldiers - Math.Max(fortified ? 10000 : 0, incoming.Sum(u => (long)u.Soldiers));
                bool emergency = usable <= 0;
                if (emergency)
                {
                    // Only an unthreatened pass guarding a city can release its last reserve. Prefer
                    // normal reinforcements and leave the remainder at the pass if the gap is small.
                    if (!fortified || source.Kind == SettlementKind.City || !need.Urgent ||
                        need.Place.Kind != SettlementKind.City || incoming.Length != 0 || IsAttackDestination(source.Id) ||
                        !engine.CanStartSettlementWork(source.Id) ||
                        City(source.Id) != City(need.Place.Id) && !Geography.Borders(source.Id, need.Place.Id)) continue;
                    usable = Math.Min(source.Soldiers, need.Shortage);
                }
                var leader = CommandersAt(source.Id)[0];
                long maximum = fortified ? Math.Min(10000, Capacity(leader)) : Capacity(leader);
                uint amount = (uint)Math.Min(Math.Min(usable, maximum), need.Space);
                if (amount == 0 || Basic([leader], true) is not { } pair ||
                    TravelEstimate(source, need.Place, pair) > deadline ||
                    RouteFrom(source, pair.Land, pair.Naval, order, Policies(true), amount) is not
                        { Obstacle: false, HostileBuilding: false } route || route.Days > deadline) continue;
                var risk = AssessMarch(source, need.Place.Id, route, pair.Land, pair.Naval, amount,
                    Ability(leader).Leadership, entering: true);
                long arrival = risk?.Delivery(amount) ?? amount;
                if (arrival == 0) continue;
                // Retain the real deadline. Give the safer column preference within that window.
                long cost = route.Days + (amount - arrival) * deadline / amount;
                options.Add((source, leader, amount, route.Days, emergency, cost));
            }
            foreach (var option in options.OrderBy(o => o.Emergency).ThenBy(o => o.Cost).ThenBy(o => o.Days)
                .ThenByDescending(o => o.Amount))
            {
                var plan = PlanSortie(option.Place, [option.Leader], option.Amount, order, need.Place, null, true, true, 0,
                    Corps.Treasury.Money);
                if (plan is { Route: { Obstacle: false, HostileBuilding: false } } && plan.Route.Days <= deadline &&
                    ReturnRisk(option.Place, plan)?.Delivery(plan.Command.Soldiers) != 0)
                    yield return plan.Command;
            }
        }
    }
}
