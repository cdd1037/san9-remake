using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public enum NavigationStatus { Moving, Arrived, Waiting, Unreachable, Planning }

/// <summary>Optional coarse destination and short-lived local history, independent of the player's waypoint.</summary>
public sealed record NavigationLookahead(
    [property: JsonRequired] WorldPosition? Position,
    [property: JsonRequired] WorldPosition? Previous = null,
    [property: JsonRequired] int RecoveryDays = 0)
{
    internal const int RecoveryDuration = 3;
    internal const int StageLength = 25;

    internal WorldPosition? IntermediatePoint(WorldPosition start, WorldPosition target)
    {
        if (Position is not { } point) return null;
        var from = MapCoordinates.Cell(start);
        var stage = MapCoordinates.Cell(point);
        // Replan before reaching the stage, and never aim at the center of the final cell.
        if (stage == MapCoordinates.Cell(target) || Math.Abs(from.X - stage.X) + Math.Abs(from.Y - stage.Y) < 5)
            return null;
        return point;
    }

    internal static NavigationLookahead? AfterMovement(NavigationLookahead? prior, WorldPosition? stage,
        bool avoidance, WorldPosition start, WorldPosition end)
    {
        int remaining = prior?.RecoveryDays ?? 0;
        if (!avoidance && remaining == 0) return stage is null ? null : new(stage);
        bool stalled = end == start || end == prior?.Previous;
        return new(stage, start, stalled ? RecoveryDuration : Math.Max(0, remaining - 1));
    }

    internal bool Valid => (Position is not null || Previous is not null) &&
        Position is not { X: < 0 } and not { Y: < 0 } && Previous is not { X: < 0 } and not { Y: < 0 } &&
        RecoveryDays is >= 0 and <= RecoveryDuration && (RecoveryDays == 0 || Previous is not null);
}

/// <summary>Stable domain identity; geometry alone cannot identify a collision participant.</summary>
public sealed record MapObjectReference(int Id, bool IsSettlement);

/// <summary>A daily result, not a persistent navigation plan.</summary>
public sealed record NavigationStep(WorldPosition Position, int Spent, NavigationStatus Status)
{
    public int Remainder { get; init; }
    public ImmutableArray<WorldPosition> Steps { get; init; } = [];
    public NavigationLookahead? Lookahead { get; init; }
    public MapOccupancy? Collision { get; init; }
    public bool Arrived => Status == NavigationStatus.Arrived;
}
