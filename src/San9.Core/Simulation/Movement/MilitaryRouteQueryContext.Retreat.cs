using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed partial class MilitaryRouteQueryContext
{
    // Plan a fresh return route. The old contact only affects the time needed to disengage.
    // Only the shortlisted places need an entrance check and a strategic route.
    public (int? Destination, int Searches, bool Incomplete) AttackRetreat(UnitState unit, int? rootCorpsId,
        Func<SettlementState, MilitaryRouteEstimate, bool>? accept = null, MilitaryThreatMap? geography = null)
    {
        var world = World;
        Dictionary<int, (long Soldiers, long Wounded)> inbound = [];
        HashSet<int> attacked = [];
        HashSet<int> leaving = [];
        foreach (var other in world.Units.Values)
        {
            if (other.Id == unit.Id || other.IsEmbedded || other.IsPersonnel || other.FormationId is null) continue;
            if (other.OwnerId != unit.OwnerId)
            {
                if (other.Soldiers == 0 || other.HasForcedReturn) continue;
                if (other.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int main }) attacked.Add(main);
                if (other.ContactTarget is { IsSettlement: true } contact) attacked.Add(contact.Id);
                continue;
            }
            var mission = other.HasForcedReturn ? other.EffectiveOrder : other.Order;
            if (mission is not { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int to }) continue;
            var pending = inbound.GetValueOrDefault(to);
            inbound[to] = (pending.Soldiers + other.Soldiers, pending.Wounded + other.Wounded);
            if (!other.HasEnteredDailyCycle && mission.Kind == MilitaryOrderKind.Return &&
                other.ServicePlaceId is int from && from != to) leaving.Add(from);
        }

        bool Eligible(SettlementState place)
        {
            if (!UnitServicePlaceRules.IsEligible(unit, place, rootCorpsId) || !rules.TryPlace(place, out _) ||
                attacked.Contains(place.Id) && (place.Soldiers == 0 || leaving.Contains(place.Id))) return false;
            var pending = inbound.GetValueOrDefault(place.Id);
            return pending.Soldiers + place.Soldiers + unit.Soldiers <= place.SoldierCapacity &&
                pending.Wounded + place.Wounded + unit.Wounded <= MilitaryRulebook.WoundedCapacity;
        }

        // A declared attack alone need not mean imminent loss. Bound the extra travel
        // we accept to avoid each risk to half a xun. This never changes actual movement.
        const int riskDays = 5;
        var travel = rules.Travel(unit);
        var startArea = travel.AreaAt(unit.Position);
        MapOccupancy? wall = null;
        if ((unit.ActiveEngagement || unit.PassiveEngagement) && unit.ContactTarget is { IsSettlement: true } site &&
            world.Settlements.TryGetValue(site.Id, out var fort) && rules.TryPlace(fort, out var building))
        {
            var area = rules.BuildingArea(building);
            if (area.IntersectsExpanded(startArea, MapCoordinates.UnitsPerCell)) wall = area;
        }
        var nearby = world.Settlements.Values.Where(p => p.Id != unit.ServicePlaceId && Eligible(p))
            .OrderBy(p => (long)travel.OptimisticDays(startArea, rules.SettlementArea(p)) + (attacked.Contains(p.Id) ? riskDays : 0))
            .ThenBy(p => MapCoordinates.Distance(unit.Position, rules.Place(p).Position)).ThenBy(p => p.Id).Take(3);
        if (unit.ServicePlaceId is int home && world.Settlements.TryGetValue(home, out var origin) && Eligible(origin))
            nearby = nearby.Append(origin);

        int searches = 0;
        bool incomplete = false;
        (long Cost, bool UnderAttack, bool Exposed, bool Away, int Id)? best = null;
        int? start = rules.RegionAt(unit.Position);
        foreach (var place in nearby)
        {
            bool underAttack = attacked.Contains(place.Id);
            if (underAttack && best is { Cost: <= riskDays, UnderAttack: false }) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.Return, null, place.Id);
            if (!MilitaryOrders.ValidMission(world, unit, order, rules)) continue;
            searches++;
            var route = Estimate(unit.WithMilitaryOrder(order, unit.Policies, null), unit.Id);
            incomplete |= route.Status == RouteReachability.Incomplete;
            if (route.Days is not int days || accept is not null && !accept(place, route)) continue;
            // An attacker frequently starts inside hostile territory. Penalize entering another
            // enemy region, not the unavoidable first leg out of the current one.
            bool exposed = false;
            foreach (var cell in route.Cells)
            {
                if (rules.RegionAt(MapCoordinates.Center(cell)) is int region && region != start &&
                    world.Settlements.TryGetValue(region, out var crossing) && crossing.OwnerId is not null && !crossing.IsDestroyed &&
                    MilitaryDiplomacy.AutomaticEnemy(world, unit.OwnerId, crossing.OwnerId))
                {
                    exposed = true;
                    break;
                }
            }
            long cost = (long)days + (underAttack ? riskDays : 0) + (exposed ? riskDays : 0);
            // Half movement while in close contact costs one extra traversal of the initial stretch.
            if (wall is { } area && days > 1)
            {
                long delay = 0;
                for (int i = 1; i < route.Cells.Length; i++)
                {
                    var cell = route.Cells[i];
                    if (!area.IntersectsExpanded(travel.AreaAt(MapCoordinates.Center(cell)), MapCoordinates.UnitsPerCell)) break;
                    delay += travel.CellTravelCost(cell);
                }
                cost += MilitaryRouteQuery.TravelDays(travel, delay, 0);
            }
            if (best is { } previous && cost > previous.Cost) continue;
            if (days > 1 && unit.Soldiers > 0 && unit.FormationId is int land)
            {
                long pressure = 0;
                foreach (var hit in Threats(unit.OwnerId, land, unit.NavalFormationId, unit.Soldiers, place.Id,
                    route.Cells, days, entering: true, geography))
                {
                    pressure = Math.Max(pressure, hit.Soldiers);
                    if (pressure >= unit.Soldiers) break;
                }
                // A dangerous exit can still be the only way out. Limit the detour to half a xun.
                cost += Math.Min(riskDays, (pressure * riskDays + unit.Soldiers - 1) / unit.Soldiers);
            }
            var score = (cost, underAttack, exposed, place.Id != unit.ServicePlaceId, place.Id);
            if (best is null || score.CompareTo(best.Value) < 0) best = score;
        }
        return (best?.Id, searches, incomplete);
    }
}
