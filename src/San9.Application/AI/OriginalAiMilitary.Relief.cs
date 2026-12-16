using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed record ReliefNeed(SettlementState Place, long Shortage, long Space, bool Urgent);

    private bool HarborStronghold(SettlementState place) => place.Kind == SettlementKind.Facility &&
        Policy.HarborReliefTacticId is int tactic && Force.ProvidedTactics.Contains(tactic) &&
        rules.TryPlace(place, out var p) && p.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;

    private ReliefNeed? NeedAt(SettlementState place)
    {
        if (!Fortified(place) && !HarborStronghold(place)) return null;
        var attackers = Pressure(place.Id, Advanced);
        if (attackers.Length == 0 || Holdings.Homes[place.Id].Threat <= place.Soldiers || Withdrawing(place)) return null;
        var post = Holdings.Homes[place.Id];
        if (!post.ReliefChecked)
        {
            post.Relief = AssessRelief(place, attackers, post.Room);
            post.ReliefChecked = true;
        }
        return post.Relief;
    }

    private ReliefNeed? AssessRelief(SettlementState place, UnitState[] attackers, long space)
    {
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

    private (int Days, long Delivered)? ReliefRoute(SettlementState source, SettlementState target, OfficerState leader,
        (int Land, int? Naval) pair, uint amount, int deadline)
    {
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, target.Id);
        if (TravelEstimate(source, target, pair) > deadline ||
            RouteFrom(source, pair.Land, pair.Naval, order, Policies(true), amount) is not
                { Obstacle: false, HostileBuilding: false } route || route.Days > deadline) return null;
        long delivered = AssessMarch(source, target.Id, route, pair.Land, pair.Naval, amount,
            Ability(leader).Leadership, entering: true)?.Delivery(amount) ?? amount;
        return delivered > 0 ? (route.Days, delivered) : null;
    }

    private IEnumerable<DeployUnitCommand> Reinforcements(bool cross)
    {
        if (!Places.Any(s => s.ConfusionDaysRemaining == 0 && s.Soldiers > 1000 && People(s.Id).Length != 0))
            yield break;
        ReviewDefense();
        var priorities = World.Settlements.Where(s => s.OwnerId == Owner && (cross || Direct(s)) &&
                CanReceive(s) && s.ConfusionDaysRemaining == 0)
            .Select(NeedAt).OfType<ReliefNeed>().Where(t => t.Space > 0).OrderByDescending(t => t.Urgent)
            .ThenByDescending(t => t.Place.Kind == SettlementKind.City)
            .ThenByDescending(t => Defenses.Count > 0 && t.Place.Id == Defenses[0].PlaceId).ThenByDescending(t => t.Shortage);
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
                long usable = source.Soldiers - Math.Max(fortified ? 10000 : 0, Holdings.Homes[source.Id].Threat);
                var guard = GuardAt(source, relieving: need.Place.Id, urgent: need.Urgent);
                usable -= guard?.Protected ?? 0;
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
                var officers = AvailableCommanders(source.Id, guard);
                if (officers.Length == 0 || guard?.CommanderId is not null && officers.Length < 2) continue;
                var leader = officers[0];
                long maximum = fortified ? Math.Min(10000, Capacity(leader)) : Capacity(leader);
                uint amount = (uint)Math.Min(Math.Min(usable, maximum), need.Space);
                if (amount == 0 || Basic([leader], true) is not { } pair ||
                    ReliefRoute(source, need.Place, leader, pair, amount, deadline) is not { } arrival) continue;
                long cost = arrival.Days + (amount - arrival.Delivered) * deadline / amount;
                options.Add((source, leader, amount, arrival.Days, emergency, cost));
            }
            foreach (var option in options.OrderBy(o => o.Emergency)
                .ThenByDescending(o => Holdings.Homes[o.Place.Id].Defends == need.Place.Id).ThenBy(o => o.Cost).ThenBy(o => o.Days)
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
