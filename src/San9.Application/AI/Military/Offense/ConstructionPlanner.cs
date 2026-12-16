using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class ConstructionPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, TacticSelection selection, AiRandom random)
{
    internal bool TryConstruct(AttackOrigin lead, ImmutableArray<int> regions, AiGroup group) =>
        forces.Rules.ConstructionFormations is not null &&
        AlternateConstructionRegion(lead.Place, regions) is int site && Construct(lead, group, site);

    private int? AlternateConstructionRegion(SettlementState source, ImmutableArray<int> regions)
    {
        if (regions.Length <= 2 || source.Kind != SettlementKind.City) return null;
        var intermediate = regions[1..^1];
        int candidate = intermediate[^1];
        if (!forces.Content.UnbuiltPlaces.Any(p => p.Id == candidate) ||
            forces.World.Settlements.Any(s => s.Id == candidate && !s.IsDestroyed)) return null;
        var target = forces.World.Settlements.FirstOrDefault(s => s.Id == regions[^1] && !s.IsDestroyed && !s.IsDormant);
        if (target is null || target.Soldiers <= source.Soldiers / 2 ||
            forces.World.Units.Any(u => forces.Direct(u) && Active(u) && navigation.ProjectedOrder(u)?.SettlementId == target.Id) ||
            forces.World.Units.Any(u => Active(u) && forces.Rules.RegionAt(u.Position) == candidate) ||
            intermediate.Any(id => forces.World.Settlements.Any(s => s.Id == id && s.OwnerId == forces.Owner && !s.IsDestroyed))) return null;
        return random.Percent(25 * intermediate.Length) ? candidate : null;
    }

    private bool Construct(AttackOrigin origin, AiGroup group, int targetRegion)
    {
        var source = origin.Place;
        if (!orders.More || forces.Rules.ConstructionFormations is not { } fixedPair) return false;
        var people = selection.AttackPeople(forces.CommandersAt(source.Id), false);
        if (people.Length == 0) return false;
        uint soldiers = (uint)Math.Max(0, Math.Min(source.Soldiers - origin.Reserve, forces.Capacity(people[0])));
        if (soldiers < MinimumAttack(source)) return false;
        soldiers = Math.Min(soldiers, forces.Rules.Formations[fixedPair.LandFormationId].SoldierCapacity);
        if (fixedPair.NavalFormationId is int naval) soldiers = Math.Min(soldiers, forces.Rules.Formations[naval].SoldierCapacity);
        int leadership = people.Max(p => forces.Ability(p).Leadership);
        var region = forces.Content.UnbuiltPlaces.FirstOrDefault(p => p.Id == targetRegion &&
            !forces.World.Settlements.Any(s => s.Id == p.Id && !s.IsDestroyed));
        if (region is null) return false;
        // Preserve authored order when site scores tie; dictionary order is not a tie-breaker.
        var site = forces.Content.Military!.ConstructionSites.Where(s => s.RegionId == region.Id)
            .Select(s => (Site: s, Route: navigation.RouteFrom(source, fixedPair.LandFormationId, fixedPair.NavalFormationId,
                new(MilitaryOrderKind.Move, s.Position, null), forces.Policies(), soldiers)))
            .Where(p => p.Route is { Obstacle: false, HostileBuilding: false } path &&
                risks.AssessMarch(source, targetRegion, path, fixedPair.LandFormationId, fixedPair.NavalFormationId,
                    soldiers, leadership) is null)
            .OrderBy(p => p.Route!.CellCount + MapCoordinates.Distance(region.Position, p.Site.Position) / MapCoordinates.UnitsPerCell)
            .Select(p => p.Site).FirstOrDefault();
        if (site is null) return false;
        var facilities = site.FacilityIds.Select(id => forces.Rules.Facilities[id]).Where(f => f.Buildable &&
            f.ConstructionCost <= forces.Corps.Treasury.Money && (f.RequiredTacticId is not int required ||
                selection.HasTactic(people, required))).ToArray();
        FacilityRule[] shape = [];
        if (group == AiGroup.ReducedActivity && random.Percent(33))
        {
            if (site.PreferenceDirections.HasFlag(ConstructionDirection.Horizontal))
                shape = facilities.Where(f => f.Footprint.Width > f.Footprint.Height || f.Footprint == new Footprint(3, 3)).ToArray();
            else if (site.PreferenceDirections.HasFlag(ConstructionDirection.Vertical))
                shape = facilities.Where(f => f.Footprint.Height > f.Footprint.Width || f.Footprint == new Footprint(3, 3)).ToArray();
        }
        if (shape.Length == 0) shape = facilities.Where(f => forces.Policy.OrdinaryFacilityIds.Contains(f.Id)).ToArray();
        var top = (forces.Corps.Treasury.Money <= 5000
            ? shape.OrderBy(f => f.ConstructionCost) : shape.OrderByDescending(f => f.ConstructionCost)).Take(3).ToArray();
        if (top.Length == 0) return false;
        var facility = top[random.Next(top.Length)];
        var command = orders.Command((id, owner, sequence) => new ConstructFacilityCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers,
            region.Id, facility.Id, site.Position) { Policies = forces.Policies() });
        return orders.Send(orders.Legal(command) ? command : null);
    }
}
