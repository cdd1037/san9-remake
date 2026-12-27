using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Navigation;

internal sealed class MarchRiskEvaluator(CorpsForces forces, MilitaryNavigation navigation, GarrisonIntel garrisons)
{
    private Dictionary<int, Battery>? batteries;

    internal void Invalidate() => batteries?.Clear();

    private Battery EnemyBattery(int id)
    {
        batteries ??= [];
        if (batteries.TryGetValue(id, out var known)) return known;
        var site = forces.GetSettlement(id)!;
        long free = forces.Fortified(site) ? site.Soldiers : 0;
        foreach (var unit in forces.World.Units)
            if (unit.OwnerId != site.OwnerId && CanContribute(unit) && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == id)
                free = Math.Max(0, free - unit.Soldiers);
        return batteries[id] = new(site, garrisons.Strength(site), free);
    }

    internal MarchRisk? AssessMarch(SettlementState source, int target, Route route,
        int land, int? naval, uint soldiers, int leadership, bool entering = false)
        => AssessMarch(source.Morale, target, route, land, naval, soldiers, leadership, entering);

    internal MarchRisk? AssessMarch(int morale, int target, Route route,
        int land, int? naval, uint soldiers, int leadership, bool entering = false, int departureDelay = 0)
    {
        if (route.Days <= (entering ? 1 : 0) || route.Cells.IsDefaultOrEmpty) return null;
        var threats = navigation.Threats(route, target, land, naval, soldiers, entering, departureDelay);
        bool sorties = route.CrossesGarrison && !entering && (long)route.Days + departureDelay > ReinforcementWindow && !forces.Force.IsBarbarian;
        if (threats.Count == 0 && !sorties) return null;
        var column = new CombatStrength(soldiers, morale, leadership, 1, 10);
        var risk = new MarchRisk();
        foreach (var hit in threats)
        {
            if (!hit.IsSettlement)
            {
                if (hit.Soldiers > risk.Interceptors.GetValueOrDefault(hit.Id).Troops)
                    risk.Interceptors[hit.Id] = (hit.Soldiers, hit.Start, hit.End);
                continue;
            }
            var battery = EnemyBattery(hit.Id);
            if (!risk.Sites.TryGetValue(hit.Id, out var exposure)) risk.Sites[hit.Id] = exposure = new(battery);
            uint damage = CombatMath.TroopDamage(battery.Strength, column, hit.Attack, hit.Defense, false, 0, hit.Rockfall);
            exposure.Days += hit.End - hit.Start;
            exposure.First = Math.Min(exposure.First, hit.Start);
            if (risk.Strongest is null || exposure.Guard > risk.Strongest.Guard) risk.Strongest = exposure;
            long loss = damage * (hit.End - hit.Start);
            exposure.Loss += loss;
            risk.Loss += loss;
            if (damage > 0) risk.Fire.Add(new(hit.Id, hit.Start, hit.End, damage));
        }
        if (sorties) ProjectSorties(target, route, forces.Rules.Travel(land, naval, soldiers), soldiers, risk, departureDelay);
        if (risk.Sites.Count + risk.Interceptors.Count > 1) CheckFlanks(threats, risk);
        return risk.Sites.Count + risk.Interceptors.Count == 0 ? null : risk;
    }

    internal MarchRisk? AttackRisk(Sortie plan, int wait = 0)
    {
        var command = plan.Command;
        var home = forces.GetSettlement(command.SettlementId)!;
        return AssessMarch(home.Morale, command.Order.SettlementId!.Value, plan.Route, command.FormationId,
            command.NavalFormationId, command.Soldiers, command.OfficerIds.Max(id => forces.Abilities[id].Leadership),
            departureDelay: wait);
    }

    internal MarchRisk? ReturnRisk(ReturnMarch march) =>
        AssessMarch(march.Source, march.Destination, march.Route, march.Land, march.Naval, march.Soldiers,
            march.Members.Max(p => forces.Ability(p).Leadership), entering: true);

    // Only the next planning boundary can produce a new column. Look at occupied
    // regions along the route, never the opponent's tasks, treasury or future orders.
    private void ProjectSorties(int destination, Route route, UnitTravel column, uint soldiers, MarchRisk risk, int departureDelay)
    {
        if (forces.March is not { } march || column.DailyBudget <= 0 ||
            forces.GetSettlement(destination) is not { OwnerId: int defender } target || defender == forces.Owner) return;
        if (MilitaryDiplomacy.WarTarget(target, forces.Rules) is null &&
            !MilitaryDiplomacy.AutomaticEnemy(forces.World, defender, forces.Owner)) return;
        var travel = forces.Rules.Travel(march.Land, march.Naval, ConvoySize);
        long cost = 0, end = 0;
        for (int i = 1; i < route.CellCount - 1 && end < route.Days; i++)
        {
            // Match the day boundaries of Threats. A slow pass and a road of equal
            // length give the garrison different amounts of time to react.
            var cell = route.Cells[i];
            cost += column.CellTravelCost(cell);
            long day = Math.Min(route.Days, cost / column.DailyBudget);
            if (day <= end) continue;
            end = day;
            if (day + departureDelay <= ReinforcementWindow) continue;
            var p = MapCoordinates.Center(cell);
            if (forces.Rules.RegionAt(p) is not int region || region == destination || risk.Sites.ContainsKey(region) ||
                forces.GetSettlement(region) is not { Soldiers: > 0, Morale: > 0, ConfusionDaysRemaining: 0 } post ||
                post.OwnerId != defender || !CanReceive(post) || !forces.Fortified(post)) continue;
            var area = forces.Rules.SettlementArea(post);
            long window = day + departureDelay - ReinforcementWindow;
            if (travel.OptimisticDays(area, travel.AreaAt(p)) > window) continue;
            var battery = EnemyBattery(post.Id);
            long available = battery.CounterattackCapacity ??= AvailableForInterception(battery, defender, march);
            uint response = InterceptionSize(post, available, uint.MaxValue, soldiers);
            if (response == 0 || response < soldiers / 2 || !DirectApproach(area, p, travel, window)) continue;
            var exposure = new Exposure(battery)
            {
                First = day - 1, Sortie = response / 2
            };
            risk.Sites.Add(region, exposure);
            if (risk.Strongest is null || exposure.Guard > risk.Strongest.Guard) risk.Strongest = exposure;
        }
    }

    private long AvailableForInterception(Battery battery, int defender, (int Land, int? Naval) march)
    {
        int region = battery.Site.Id;
        long available = battery.FreeGarrison - 10000;
        if (available <= 0 || forces.World.Units.Any(u => u.OwnerId != defender && CanContribute(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == region)) return 0;
        return Math.Min(available, garrisons.Commandable(battery.Site, march).Column);
    }

    // Test a direct response on static terrain without a second path search.
    private static bool DirectApproach(MapOccupancy home, WorldPosition destination, UnitTravel travel, long days)
    {
        long budget = days * travel.DailyBudget;
        var p = home.Position;
        while (p != destination)
        {
            int dx = destination.X - p.X, dy = destination.Y - p.Y;
            p = Math.Abs(dx) >= Math.Abs(dy) ? new(p.X + Math.Sign(dx), p.Y) : new(p.X, p.Y + Math.Sign(dy));
            if (home.IntersectsExpanded(travel.AreaAt(p), 0)) continue;
            if (travel.Map.PassageCost(p, travel.Shape, travel.Mode, []) is not int step || (budget -= step) < 0)
                return false;
        }
        return true;
    }

    private void CheckFlanks(IReadOnlyList<RouteThreat> threats, MarchRisk risk)
    {
        long PressureOf(RouteThreat hit) => hit.IsSettlement ? risk.Sites[hit.Id].Guard : hit.Soldiers;
        WorldPosition PositionOf(RouteThreat hit) => hit.IsSettlement
            ? forces.Rules.Place(risk.Sites[hit.Id].Battery.Site).Position : forces.GetUnit(hit.Id)!.Position;
        // The query emits contacts in route order. Only overlapping intervals on
        // different sides can pin the same column. Use the worst pair once.
        for (int i = 1; i < threats.Count; i++)
        {
            var a = threats[i];
            for (int j = i - 1; j >= 0 && threats[j].End > a.Start; j--)
            {
                var b = threats[j];
                if (a.Id == b.Id && a.IsSettlement == b.IsSettlement) continue;
                var left = PositionOf(a);
                var right = PositionOf(b);
                var p = a.Position;
                if (!OppositeSides(left, right, p)) continue;
                long first = PressureOf(a), second = PressureOf(b);
                long extra = Math.Min(first, second) / 2;
                if (extra <= risk.Flank) continue;
                var stronger = first > second ? a : b;
                risk.Flank = extra;
                risk.FlankedAt = (stronger.IsSettlement, stronger.Id);
            }
        }
    }
}
