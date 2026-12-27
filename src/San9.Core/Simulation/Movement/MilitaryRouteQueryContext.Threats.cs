using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>One interval of potential contact. Start is inclusive and End exclusive, measured in march days.</summary>
public readonly record struct RouteThreat(int Id, bool IsSettlement, long Start, long End, long Soldiers,
    CombatProfile Attack, CombatProfile Defense, bool Rockfall, WorldPosition Position);

public sealed partial class MilitaryRouteQueryContext
{
    private MilitaryThreatMap? buildings;
    private MilitaryThreatMap? field;
    private readonly List<MilitaryThreatMap.Site> nearby = [];
    private readonly Dictionary<(int Site, int Owner, bool DeclaringWar), bool> canFire = [];

    // Reuse the chosen coarse route. Never plan a hypothetical pursuit or advance the combat simulation.
    // Returned intervals are relative to departure. Other forces can move while this column waits.
    // Returning units enter before combat. A construction team remains exposed at its work site.
    public IReadOnlyList<RouteThreat> Threats(int owner, int land, int? naval, uint soldiers, int destination,
        ImmutableArray<MapCell> cells, int days, bool entering, MilitaryThreatMap? geography = null,
        int departureDelay = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(departureDelay);
        int last = entering ? days - 1 : days;
        if (last <= 0 || cells.IsDefaultOrEmpty) return [];
        var travel = rules.Travel(land, naval, soldiers);
        if (travel.DailyBudget <= 0) return [];
        var world = World;
        int? opponent = !entering && world.Settlements.TryGetValue(destination, out var target) && target.OwnerId != owner
            ? MilitaryDiplomacy.WarTarget(target, rules) : null;
        var sites = geography ?? (buildings ??= new(rules, world.Settlements.Values));
        field ??= new(rules, world.Units.Values);
        List<RouteThreat>? result = null;
        long cost = 0, day = 0;
        for (int i = cells.Length == 1 ? 0 : 1; i < cells.Length && day < last; i++)
        {
            var cell = cells[i];
            cost += travel.CellTravelCost(cell);
            long end = i == cells.Length - 1 ? last : Math.Min(last, cost / travel.DailyBudget);
            if (end <= day) continue;
            long start = day;
            day = end;
            var point = MapCoordinates.Center(cell);
            if (rules.Formation(land, naval, point).Combat is not { } defense) continue;
            var body = travel.AreaAt(point);
            sites.Collect(body, destination, nearby);
            foreach (var site in nearby)
            {
                var building = world.Settlements[site.Id];
                bool declaringWar = opponent.HasValue && building.OwnerId == opponent;
                var key = (site.Id, owner, declaringWar);
                if (!canFire.TryGetValue(key, out bool hostile))
                    canFire[key] = hostile = FacilityCombat.Active(building) && building.OwnerId != owner &&
                        (declaringWar || MilitaryDiplomacy.Work(world, site.Id, rules) ||
                            MilitaryDiplomacy.AutomaticEnemy(world, building.OwnerId!.Value, owner));
                if (hostile && body.IntersectsExpanded(site.Area, rules.FacilityAttackRange(building, point, world.Settlements.Values)))
                    (result ??= []).Add(new(site.Id, true, start, end, building.Soldiers, site.Combat, defense, site.Rockfall, point));
            }

            field.Collect(body, -1, nearby);
            foreach (var site in nearby)
            {
                var enemy = world.Units[site.Id];
                long ready = Math.Max(start, enemy.DepartureDaysRemaining - departureDelay);
                if (ready >= end || enemy.OwnerId != opponent && !MilitaryDiplomacy.AutomaticEnemy(world, enemy.OwnerId, owner)) continue;
                int range = MilitaryCombat.UnitRange(world, enemy, body, null, rules);
                bool direct = range > 0 && body.IntersectsExpanded(site.Area, range);
                if (!direct && !CanIntercept(enemy, body, soldiers, end + departureDelay)) continue;
                // A field unit is mobile. Its current position is less predictive with every passing xun.
                const int xun = 10;
                long pressure = enemy.Soldiers * (long)xun / (xun + ready + departureDelay) / (direct ? 1 : 2);
                if (pressure > 0) (result ??= []).Add(new(site.Id, false, ready, end, pressure, site.Combat, defense, false, point));
            }
        }
        return result ?? [];
    }

    // An optional response carries less weight than an enemy already in range. Approximate the
    // commander's odds with headcounts, then check a direct approach only, without a path search.
    private bool CanIntercept(UnitState enemy, MapOccupancy column, uint soldiers, long end)
    {
        if (enemy.Order is null || enemy.CommanderId is not int id ||
            rules.Formation(enemy).Vision is not { } vision ||
            !FormationVisionGeometry.Contains(enemy.Position, enemy.Facing, column.Position, vision,
                UnitPolicyQueries.AdditionalVision(enemy, rules)) ||
            !World.Officers.TryGetValue(id, out var leader) ||
            !UnitPolicyDecisions.Attack(enemy.Policies.AttackApproachingEnemies, leader.Personality,
                enemy.Soldiers * 100L / Math.Max(1u, soldiers))) return false;
        var travel = rules.Travel(enemy);
        long budget = (end - enemy.DepartureDaysRemaining) * travel.DailyBudget;
        var p = enemy.Position;
        if (budget <= 0) return false;
        while (p != column.Position)
        {
            int dx = column.Position.X - p.X, dy = column.Position.Y - p.Y;
            p = Math.Abs(dx) >= Math.Abs(dy) ? new(p.X + Math.Sign(dx), p.Y) : new(p.X, p.Y + Math.Sign(dy));
            if (travel.Map.StaticPassageCost(p, travel.Mode) is not int cost || (budget -= cost) < 0) return false;
            int reach = MilitaryCombat.UnitRange(World, enemy, column, null, rules, p);
            if (reach > 0 && travel.AreaAt(p).IntersectsExpanded(column, reach)) return true;
        }
        return false;
    }
}
