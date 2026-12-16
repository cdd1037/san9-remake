using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Only the next planning boundary can produce a new column. Look at occupied
    // regions along the route, never the opponent's tasks, treasury or future orders.
    private void ProjectSorties(int destination, Route route, UnitTravel column, uint soldiers, MarchRisk risk, int departureDelay)
    {
        if (engine.GetSettlement(destination)?.OwnerId is not int defender ||
            !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march) ||
            !rules.ValidFormationPair(march, rules.BasicNavalFormationId) || column.DailyBudget <= 0) return;
        var travel = rules.Travel(march, rules.BasicNavalFormationId, 10000);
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
            if (rules.RegionAt(p) is not int region || region == destination || risk.Sites.ContainsKey(region) ||
                engine.GetSettlement(region) is not { Soldiers: >= 20000, Morale: > 0, ConfusionDaysRemaining: 0 } post ||
                post.OwnerId != defender || !CanReceive(post) || !Fortified(post) ||
                !MilitaryDiplomacy.AutomaticEnemy(World, defender, Owner)) continue;
            var area = rules.SettlementArea(post);
            long window = day + departureDelay - ReinforcementWindow;
            if (travel.OptimisticDays(area, travel.AreaAt(p)) > window) continue;
            var battery = EnemyBattery(post.Id);
            long available = battery.CounterattackCapacity ??= AvailableForInterception(battery, defender, march);
            if (available < Math.Max(8000, soldiers / 2) || !DirectApproach(area, p, travel, window)) continue;
            var exposure = new Exposure(battery)
            {
                First = day - 1, Sortie = Math.Min(available, Math.Max(8000, soldiers)) / 2
            };
            risk.Sites.Add(region, exposure);
            if (risk.Strongest is null || exposure.Guard > risk.Strongest.Guard) risk.Strongest = exposure;
        }
    }

    private long AvailableForInterception(Battery battery, int defender, int march)
    {
        int region = battery.Site.Id;
        long available = Math.Min(25000, battery.FreeGarrison - 10000);
        if (available < 8000 || World.Units.Any(u => u.OwnerId != defender && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == region)) return 0;
        var enemy = World.Forces.First(f => f.Id == defender);
        if (!rules.CanSelectFormation(enemy, march)) return 0;
        return Math.Min(available, Commandable(battery.Site, enemy, single: true));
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

    private long ApproachingCover(int site, long deadline)
    {
        // Attackers in contact have already reduced the battery's free garrison.
        if (deadline <= 0 || engine.GetSettlement(site) is not { } target) return 0;
        long soldiers = 0;
        foreach (var unit in World.Units)
            if (Active(unit) && unit.ContactTarget is null &&
                unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == site &&
                PartnersAgainst(target, unit.OwnerId) && ArrivesWithin(unit, order, (int)Math.Min(int.MaxValue, deadline)))
                soldiers += unit.Soldiers;
        return soldiers;
    }

    private static long ScreenDeadline(List<Column> plans, int site)
    {
        long deadline = long.MaxValue;
        foreach (var (sortie, _, risk) in plans)
            if (risk?.Sites.TryGetValue(site, out var hit) == true)
                deadline = Math.Min(deadline, hit.First + sortie.Command.DepartureDelayDays);
        return deadline == long.MaxValue ? 0 : deadline;
    }

    private Sortie? PinningAttack(SettlementState target, Reserves reserves, List<Column> plans, long money)
    {
        if (target.OwnerId is null || money < 0) return null;
        Exposure? worst = null;
        foreach (var (plan, credit, risk) in plans)
        {
            if (risk?.Strongest is not { } hit || hit.Guard < credit / 2 || hit.Guard <= (worst?.Guard ?? 0) ||
                hit.Battery.Site.OwnerId != target.OwnerId) continue;
            worst = hit;
        }
        if (worst is null) return null;
        var cover = worst.Battery.Site;
        long deadline = ScreenDeadline(plans, cover.Id);
        if (deadline <= 0 || Committed(cover, (int)deadline).Total > 0) return null;
        long required = PolicyFor(cover).MinimumWave(Defense(cover));
        var candidates = reserves.For(cover).Where(o => o.Potential >= required && CanStage(o.Place, cover, false) &&
                !plans.Any(p => p.Sortie.Command.SettlementId == o.Place.Id) && !IsAttackDestination(o.Place.Id))
            .OrderBy(o => TravelEstimate(o.Place, cover, o.Formations)).ThenByDescending(o => o.Potential);
        foreach (var origin in candidates)
        {
            if (TravelEstimate(origin.Place, cover, origin.Formations) > deadline) break;
            if (Math.Min(origin.Potential, Capacity(origin.Officers[0])) < required ||
                AttackTargetAlongRoute(origin.Place, cover, out _)?.Id != cover.Id) continue;
            var members = AttackPeople(origin.Officers, false, coordinated: true);
            var attack = PlanSortie(origin.Place, members, (uint)origin.Potential,
                new(MilitaryOrderKind.AttackSettlement, null, cover.Id), cover, null, false, false, 0, money);
            if (attack is null || attack.Route.Days > deadline || attack.Command.Soldiers < required ||
                attack.Route.Obstacle || AssessMarch(origin.Place, cover.Id, attack.Route, attack.Command.FormationId,
                    attack.Command.NavalFormationId, attack.Command.Soldiers, members.Max(p => Ability(p).Leadership)) is not null)
                continue;
            return attack;
        }
        return null;
    }

    private static bool OppositeSides(WorldPosition a, WorldPosition b, WorldPosition p) =>
        (long)(a.X - p.X) * (b.X - p.X) + (long)(a.Y - p.Y) * (b.Y - p.Y) < 0;

    private void CheckFlanks(IReadOnlyList<RouteThreat> threats, MarchRisk risk)
    {
        long PressureOf(RouteThreat hit) => hit.IsSettlement ? risk.Sites[hit.Id].Guard : hit.Soldiers;
        WorldPosition PositionOf(RouteThreat hit) => hit.IsSettlement
            ? rules.Place(risk.Sites[hit.Id].Battery.Site).Position : engine.GetUnit(hit.Id)!.Position;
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
