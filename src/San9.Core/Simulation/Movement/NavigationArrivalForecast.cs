using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Explicit public topology and frozen occupancy; no world, command, task or random handles.</summary>
public sealed record NavigationArrivalInput(UnitTravel Travel, WorldPosition Start, MapOccupancy Target,
    ImmutableArray<MapOccupancy> Occupancy, NavigationArrival Arrival = NavigationArrival.Range, int PreparationDays = 0,
    int MovementRemainder = 0, bool RectangularReach = false, int Range = 1,
    WorldPosition? Waypoint = null, NavigationLookahead? Lookahead = null, MapOccupancy? RelayExcludedArea = null);

public static class NavigationArrivalForecast
{
    /// <summary>Optimistic travel-time bound, ignoring obstacles and using the fastest terrain.
    /// This is not proof of reachability and must never authorize an own movement.</summary>
    public static int EarliestDays(UnitTravel travel, WorldPosition start, MapOccupancy target,
        int preparationDays = 0, int? movementRemainder = null, int maximumRange = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(preparationDays);
        if (movementRemainder is int known) ArgumentOutOfRangeException.ThrowIfNegative(known);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumRange);
        long distance = Math.Max(0, new MapOccupancy(start, travel.Shape).DistanceTo(target) - 2L * maximumRange);
        int remainder = movementRemainder ?? travel.Map.MaximumStepCost(travel.Mode) - 1;
        long cost = Math.Max(0, distance * travel.Map.MinimumStepCost(travel.Mode) - remainder);
        return (int)Math.Min(int.MaxValue, preparationDays + (cost + travel.DailyBudget - 1) / travel.DailyBudget);
    }

    public static ArrivalEstimate Evaluate(NavigationArrivalInput input, NavigationWorkBudget work, int maximumDays = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumDays);
        ArgumentOutOfRangeException.ThrowIfNegative(input.PreparationDays);
        var position = input.Start;
        int remainder = input.MovementRemainder;
        NavigationLookahead? lookahead = input.Lookahead;
        WorldPosition? waypoint = input.Waypoint;
        var travel = input.Travel;
        NavigationStep ToTarget(int budget) => travel.Map.Navigate(position, input.Target, input.Arrival,
            travel.Shape, travel.Mode, input.Occupancy, budget, maximumRange: input.Range,
            rectangularReach: input.RectangularReach, work: work, lookahead: lookahead);

        if (waypoint is null && ToTarget(0).Arrived) return new(ArrivalEstimateStatus.Known, input.PreparationDays);
        for (int day = input.PreparationDays + 1; day <= maximumDays; day++)
        {
            int budget = checked(input.Travel.DailyBudget + remainder);
            NavigationStep step;
            if (waypoint is { } via)
            {
                step = travel.Map.Navigate(position, new(via, new(1, 1)), NavigationArrival.Point, travel.Shape,
                    travel.Mode, input.Occupancy, budget, work: work, lookahead: lookahead, excluded: input.RelayExcludedArea);
                if (step.Arrived)
                {
                    waypoint = null;
                    position = step.Position;
                    lookahead = null;
                    step = ToTarget(budget - step.Spent);
                }
            }
            else step = ToTarget(budget);
            if (work.Exhausted || step.Status == NavigationStatus.Planning) return new(ArrivalEstimateStatus.Incomplete);
            if (step.Arrived && waypoint is null) return new(ArrivalEstimateStatus.Known, day);
            if (step.Status == NavigationStatus.Unreachable) return new(ArrivalEstimateStatus.Unreachable);
            // This geometry-only query repeats a fixed seed, unlike the date-dependent military forecast.
            if (step.Status == NavigationStatus.Waiting && step.Remainder == 0 && step.Spent == 0 && lookahead == step.Lookahead)
                return new(ArrivalEstimateStatus.Waiting);
            position = step.Position;
            remainder = step.Remainder;
            lookahead = step.Lookahead;
        }
        return new(ArrivalEstimateStatus.Incomplete);
    }
}
