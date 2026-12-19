using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Shared movement target, occupancy and budget rules for execution and read-only forecasts.</summary>
internal static class MilitaryNavigation
{
    internal sealed record UnitStep(NavigationStep Navigation, bool WaypointReached = false)
    {
        public WorldPosition Position => Navigation.Position;
        public int Spent => Navigation.Spent;
        public int Remainder => Navigation.Remainder;
        public NavigationStatus Status => Navigation.Status;
        public bool Arrived => Navigation.Arrived;
    }

    internal static UnitStep Advance(IWorldQuery world, UnitState unit, int? movingUnit, MilitaryRulebook rules,
        int budget, NavigationWorkBudget? work = null, GameClock? movementDate = null)
    {
        ulong seed = StableRandom.DeriveSeed(world.Simulation.InitialSeed,
            FormattableString.Invariant($"navigation:{(movementDate ?? world.Clock).DayNumber}:{unit.Id}"));
        if (unit.ActiveWaypoint is not { } via)
            return new(AdvanceDestination(world, unit, movingUnit, rules, budget, work, seed));
        var travel = rules.Travel(unit);
        var first = travel.Map.Navigate(unit.Position, new(via, new(1, 1)), NavigationArrival.Point,
            travel.Shape, travel.Mode, world.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit, null, unit),
            budget, work: work, lookahead: unit.Lookahead, randomSeed: seed, mobility: rules.Formation(unit).MovementBudget / 5,
            excluded: unit.EffectiveOrder?.SettlementId is int destination ? rules.SettlementArea(world.Settlements[destination]) : null);
        if (!first.Arrived) return new(first);
        var next = AdvanceDestination(world, unit with { Position = first.Position, Waypoint = null, Lookahead = null },
            movingUnit, rules, Math.Max(0, budget - first.Spent), work, seed ^ 0x9E3779B97F4A7C15UL);
        return new(next with { Spent = first.Spent + next.Spent, Steps = first.Steps.AddRange(next.Steps) }, true);
    }

    private static NavigationStep AdvanceDestination(IWorldQuery world, UnitState unit, int? movingUnit, MilitaryRulebook rules,
        int budget, NavigationWorkBudget? work, ulong seed)
    {
        var order = unit.EffectiveOrder!;
        var travel = rules.Travel(unit);
        var goal = Destination(world, rules, unit, travel);
        var objects = world.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, unit);
        return travel.Map.Navigate(unit.Position, goal, travel.Shape, travel.Mode, objects, budget, work,
            unit.Lookahead, seed, rules.Formation(unit).MovementBudget / 5);
    }

    internal static NavigationGoal Destination(IWorldQuery world, MilitaryRulebook rules, UnitState unit, UnitTravel travel, bool forecast = false)
    {
        var order = unit.EffectiveOrder!;
        if (order.Construction is { } site)
            return new(rules.FacilityArea(site.Position, site.FacilityTypeId), NavigationArrival.Range, RequireClearance: true);
        if (!order.IsAttack)
            return order.SettlementId is int id
                ? new(rules.SettlementArea(world.Settlements[id]), NavigationArrival.Region)
                : NavigationGoal.Point(order.Position!.Value);

        var target = MilitaryCombat.TargetArea(world, order, rules);
        var land = rules.Formations[unit.FormationId!.Value].Attack;
        bool pursuit = order.UnitId is not null;
        if (forecast)
        {
            // Only land siege weapons shorten the estimated approach. No combat simulation.
            int range = !pursuit && land is { RangedSiege: true } ? Math.Max(1, land.Range) : 1;
            return new(target, NavigationArrival.Range, range, range > 1 ? p => rules.Map.IsWater(p) ? 1 : range : null,
                RectangularReach: !pursuit, Attack: true, MovingTarget: pursuit);
        }

        var naval = unit.NavalFormationId is int ship ? rules.Formations[ship].Attack : null;
        bool water = land?.RequiresWaterContact == true || naval?.RequiresWaterContact == true;
        bool ranged = water || land?.RangedSiege == true || naval?.RangedSiege == true;
        return new(target, NavigationArrival.Range, Math.Max(Reach(land), Reach(naval)),
            ranged ? p => MilitaryCombat.ApproachRange(world, unit, order, rules, p) : null,
            RectangularReach: true, Attack: true, MovingTarget: pursuit,
            RequireClearance: water || pursuit && travel.AreaAt(unit.Position).ExceedsContactLimit(target));

        static int Reach(OrdinaryAttack? attack) => attack is { RangedSiege: true } or { RequiresWaterContact: true }
            ? Math.Max(1, checked(attack.Range + attack.MaximumElevationBonus)) : 1;
    }

    internal static int Budget(UnitState unit, MilitaryRulebook rules)
    {
        int daily = rules.Travel(unit).DailyBudget;
        bool engaged = unit.ActiveEngagement || unit.PassiveEngagement;
        return checked((engaged ? daily / 2 : daily) + unit.MovementRemainder);
    }

    internal static UnitState Apply(UnitState unit, UnitStep step) => unit with
    {
        Position = step.Position, MovementRemainder = step.Remainder,
        Facing = WorldDirections.Between(unit.Position, step.Position) ?? unit.Facing,
        Lookahead = step.Navigation.Lookahead,
        Waypoint = step.WaypointReached ? null : unit.Waypoint
    };

    internal static UnitState Commit(WorldMutation world, UnitState unit, UnitStep step, MilitaryRulebook rules, List<DomainEvent> events)
    {
        if (step.WaypointReached)
        {
            var waypoint = unit.Waypoint!.Value;
            events.Add(new UnitWaypointReachedEvent(world.Clock,
                BattleObjectContext.Capture(unit with { Position = waypoint }), waypoint));
        }
        var moved = world.AdvanceNavigation(unit.Id, step);
        var contacted = MilitaryContacts.AfterMovement(world, moved, step.Navigation.Collision, rules);
        if (contacted != moved) { world.Replace(contacted); moved = world.Units[unit.Id]; }
        events.Add(new UnitMovedEvent(world.Clock, unit.Id, unit.Position, step.Position, step.Spent, step.Status)
            { Steps = step.Navigation.Steps });
        return moved;
    }
}
