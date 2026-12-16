using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private int? AlternateConstructionRegion(SettlementState source, ImmutableArray<int> regions)
    {
        if (regions.Length <= 2 || source.Kind != SettlementKind.City) return null;
        var intermediate = regions[1..^1];
        int candidate = intermediate[^1];
        if (!content.UnbuiltPlaces.Any(p => p.Id == candidate) ||
            World.Settlements.Any(s => s.Id == candidate && !s.IsDestroyed)) return null;
        var target = World.Settlements.FirstOrDefault(s => s.Id == regions[^1] && !s.IsDestroyed && !s.IsDormant);
        if (target is null || target.Soldiers <= source.Soldiers / 2 ||
            World.Units.Any(u => Direct(u) && Active(u) && ProjectedOrder(u)?.SettlementId == target.Id) ||
            World.Units.Any(u => Active(u) && rules.RegionAt(u.Position) == candidate) ||
            intermediate.Any(id => World.Settlements.Any(s => s.Id == id && s.OwnerId == Owner && !s.IsDestroyed))) return null;
        return random.Percent(25 * intermediate.Length) ? candidate : null;
    }

    private bool Construct(AttackOrigin origin, OriginalAiGroup group, int targetRegion)
    {
        var source = origin.Place;
        if (!More || rules.ConstructionFormations is not { } fixedPair) return false;
        var people = AttackPeople(CommandersAt(source.Id), false);
        if (people.Length == 0) return false;
        uint soldiers = (uint)Math.Max(0, Math.Min(source.Soldiers - origin.Reserve, Capacity(people[0])));
        if (soldiers < MinimumAttack(source)) return false;
        soldiers = Math.Min(soldiers, rules.Formations[fixedPair.LandFormationId].SoldierCapacity);
        if (fixedPair.NavalFormationId is int naval) soldiers = Math.Min(soldiers, rules.Formations[naval].SoldierCapacity);
        int leadership = people.Max(p => Ability(p).Leadership);
        var region = content.UnbuiltPlaces.FirstOrDefault(p => p.Id == targetRegion &&
            !World.Settlements.Any(s => s.Id == p.Id && !s.IsDestroyed));
        if (region is null) return false;
        // Preserve authored order when site scores tie; dictionary order is not a tie-breaker.
        var site = content.Military!.ConstructionSites.Where(s => s.RegionId == region.Id)
            .Select(s => (Site: s, Route: RouteFrom(source, fixedPair.LandFormationId, fixedPair.NavalFormationId,
                new(MilitaryOrderKind.Move, s.Position, null), Policies(), soldiers)))
            .Where(p => p.Route is { Obstacle: false, HostileBuilding: false } path &&
                AssessMarch(source, targetRegion, path, fixedPair.LandFormationId, fixedPair.NavalFormationId,
                    soldiers, leadership) is null)
            .OrderBy(p => p.Route!.CellCount + MapCoordinates.Distance(region.Position, p.Site.Position) / MapCoordinates.UnitsPerCell)
            .Select(p => p.Site).FirstOrDefault();
        if (site is null) return false;
        var facilities = site.FacilityIds.Select(id => rules.Facilities[id]).Where(f => f.Buildable &&
            f.ConstructionCost <= Corps.Treasury.Money && (f.RequiredTacticId is not int required ||
                HasTactic(people, required))).ToArray();
        FacilityRule[] shape = [];
        if (group == OriginalAiGroup.ReducedActivity && random.Percent(33))
        {
            if (site.PreferenceDirections.HasFlag(ConstructionDirection.Horizontal))
                shape = facilities.Where(f => f.Footprint.Width > f.Footprint.Height || f.Footprint == new Footprint(3, 3)).ToArray();
            else if (site.PreferenceDirections.HasFlag(ConstructionDirection.Vertical))
                shape = facilities.Where(f => f.Footprint.Height > f.Footprint.Width || f.Footprint == new Footprint(3, 3)).ToArray();
        }
        if (shape.Length == 0) shape = facilities.Where(f => Policy.OrdinaryFacilityIds.Contains(f.Id)).ToArray();
        var top = (Corps.Treasury.Money <= 5000 ? shape.OrderBy(f => f.ConstructionCost) : shape.OrderByDescending(f => f.ConstructionCost)).Take(3).ToArray();
        if (top.Length == 0) return false;
        var facility = top[random.Next(top.Length)];
        var command = Command((id, owner, sequence) => new ConstructFacilityCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers,
            region.Id, facility.Id, site.Position) { Policies = Policies() });
        return Send(Legal(command) ? command : null);
    }
}
