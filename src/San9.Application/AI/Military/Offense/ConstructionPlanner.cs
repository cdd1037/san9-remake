using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed record ConstructionOrder(ConstructFacilityCommand Command, int Days, int Cost);

internal sealed class ConstructionPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, TacticSelection selection)
{
    private PersonPlace? Candidate(SettlementState source, SettlementState target, ImmutableArray<int> regions)
    {
        if (regions.IsDefaultOrEmpty || regions.Length <= 2 || source.Kind != SettlementKind.City || forces.Force.IsBarbarian) return null;
        var intermediate = regions[1..^1];
        int candidate = intermediate[^1];
        if (target.Soldiers == 0 || forces.Content.UnbuiltPlaces.FirstOrDefault(p => p.Id == candidate) is not { } region ||
            forces.World.Settlements.Any(s => s.Id == candidate && !s.IsDestroyed) ||
            forces.World.Units.Any(u => u.OwnerId == forces.Owner && Active(u) &&
                u.EffectiveOrder?.Kind != MilitaryOrderKind.Construct && navigation.ProjectedOrder(u)?.SettlementId == target.Id) ||
            forces.World.Units.Any(u => u.Order?.Construction?.RegionId == candidate) ||
            intermediate.Any(id => forces.World.Settlements.Any(s => s.Id == id && s.OwnerId == forces.Owner && !s.IsDestroyed))) return null;
        return region;
    }

    // An engineer joins the commander only when the site requires one. Keep a
    // resident at home and use the same skills and discounts as the real order.
    private IEnumerable<(FacilityRule Type, ImmutableArray<int> People, int Cost)> Options(
        ConstructionSite site, AttackOrigin origin, AiGroup group)
    {
        var officers = origin.Officers;
        var directions = group == AiGroup.ReducedActivity ? site.PreferenceDirections : ConstructionDirection.None;
        bool Preferred(FacilityRule f) => directions.HasFlag(ConstructionDirection.Horizontal)
            ? f.Footprint.Width > f.Footprint.Height || f.Footprint == new Footprint(3, 3)
            : directions.HasFlag(ConstructionDirection.Vertical) &&
                (f.Footprint.Height > f.Footprint.Width || f.Footprint == new Footprint(3, 3));
        foreach (var type in site.FacilityIds.Select(id => forces.Rules.Facilities[id])
            .Where(f => f.Buildable && (Preferred(f) || forces.Policy.OrdinaryFacilityIds.Contains(f.Id)))
            .OrderByDescending(Preferred).ThenByDescending(f => f.CanHostPersons)
            .ThenByDescending(f => f.MaxDurability).ThenBy(f => f.ConstructionCost))
        {
            var leader = officers[0];
            OfficerState? expert = null;
            if (type.RequiredTacticId is int required && !selection.HasTactic([leader], required))
            {
                if (officers.Length <= 2) continue;
                expert = officers.Skip(1).FirstOrDefault(p => selection.HasTactic([p], required));
                if (expert is null) continue;
            }
            int discount = type.CostReductionTacticId is int skill
                ? (selection.HasTactic([leader], skill) ? 1 : 0) +
                    (expert is not null && selection.HasTactic([expert], skill) ? 1 : 0) : 0;
            int cost = type.Cost(discount);
            if (cost > forces.OffensiveFunds) continue;
            yield return (type, expert is null ? [leader.Id] : [leader.Id, expert.Id], cost);
        }
    }

    internal ConstructionOrder? Plan(AttackOrigin origin, AiGroup group, SettlementState target, ImmutableArray<int> regions)
    {
        if (!orders.More || forces.Rules.ConstructionFormations is not { } pair ||
            Candidate(origin.Place, target, regions) is not { } region) return null;
        var source = origin.Place;
        int land = pair.LandFormationId;
        int? ship = pair.NavalFormationId;
        var leader = origin.Officers[0];
        uint soldiers = (uint)Math.Min(origin.Available, Math.Min(forces.Capacity(leader), forces.FormationCapacity((land, ship))));
        if (soldiers < MinimumAttack(source) ||
            navigation.Departure(source, land, ship, forces.Policies(), soldiers) is not { } unit) return null;
        var army = forces.Rules.Formations[land].FootprintFor(soldiers);
        var fleet = ship is int naval ? forces.Rules.Formations[naval].FootprintFor(soldiers) : army;
        var largest = new MapOccupancy(unit.Position, new(Math.Max(army.Width, fleet.Width), Math.Max(army.Height, fleet.Height)));
        int leadership = forces.Ability(leader).Leadership;
        ConstructionOrder? best = null;
        long score = long.MaxValue;
        var checkedShapes = new HashSet<Footprint>();
        foreach (var site in forces.Content.Military!.ConstructionSites)
        {
            if (site.RegionId != region.Id) continue;
            long offset = MapCoordinates.Distance(region.Position, site.Position) / MapCoordinates.UnitsPerCell;
            if (offset >= score) continue;
            checkedShapes.Clear();
            foreach (var (type, people, cost) in Options(site, origin, group))
            {
                // Allow contact at the nearest edge with either footprint. Ties stay in authored order.
                long distance = largest.DistanceTo(forces.Rules.FacilityArea(site.Position, type.Id));
                if (checkedShapes.Contains(type.Footprint) || offset + distance / MapCoordinates.UnitsPerCell >= score) continue;
                var command = (ConstructFacilityCommand)orders.Command((id, owner, sequence) =>
                    new ConstructFacilityCommand(id, owner, sequence, source.Id, people, soldiers,
                        region.Id, type.Id, site.Position) { Policies = unit.Policies });
                if (!orders.Legal(command)) continue;
                // Equipment and officers affect eligibility. For an eligible type only the
                // footprint changes the builder's approach to this location.
                checkedShapes.Add(type.Footprint);
                var order = new MilitaryOrder(MilitaryOrderKind.Construct, null, null)
                    { Construction = new(region.Id, type.Id, site.Position, leader.Id) };
                if (navigation.RouteTo(unit, order) is not { Obstacle: false, HostileBuilding: false } route ||
                    risks.AssessMarch(source, region.Id, route, land, ship, soldiers, leadership) is not null) continue;
                if (offset + route.CellCount >= score) break;
                int daily = type.DailyProgress(soldiers, leadership, type.MaxDurability);
                int days = (type.MaxDurability - 1) / daily + 1;
                best = new(command, route.Days + days + ReinforcementWindow, cost);
                score = offset + route.CellCount;
                break;
            }
        }
        return best;
    }
}
