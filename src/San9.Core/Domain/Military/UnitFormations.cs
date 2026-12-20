using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace San9.Core.Domain;

/// <summary>A movement topology and time scale shared by execution and forecasts.</summary>
public sealed record UnitTravel(BattlefieldMap Map, Footprint Shape, TravelMode Mode, int DailyBudget)
{
    public MapOccupancy AreaAt(WorldPosition position) => new(position, Map.ShapeAt(position, Shape));
    /// <summary>Cost of entering a whole strategic cell, excluding endpoint offsets and avoidance penalties.</summary>
    public long CellTravelCost(MapCell cell) =>
        (long)(Map.EndpointPassageCost(MapCoordinates.Center(cell), Mode) ?? 0) * MapCoordinates.UnitsPerCell;
    public IEnumerable<WorldPosition> Entrances(MapOccupancy place) => Map.Entrances(place, Shape);

    /// <summary>Optimistic travel time on the fastest terrain, for ranking before a route query.</summary>
    public int OptimisticDays(MapOccupancy from, MapOccupancy to)
    {
        int cost = Map.MinimumStepCost(Mode);
        if (cost <= 0 || DailyBudget <= 0) return int.MaxValue;
        long distance = Math.Max(0, from.DistanceTo(to) - Shape.Width - Shape.Height);
        return (int)Math.Min(int.MaxValue, distance * cost / DailyBudget);
    }
}

public sealed partial class MilitaryRulebook
{
    private readonly ConcurrentDictionary<(int, int?, Footprint, Footprint), UnitTravel> travelProfiles = new();

    public int? NavalFormationForDeployment(int formationId) =>
        Formations[formationId].TravelMode == TravelMode.Land ? BasicNavalFormationId : null;

    public FormationRule Formation(UnitState unit, WorldPosition? position = null) =>
        Formation(unit.FormationId!.Value, unit.NavalFormationId, position ?? unit.Position);

    public FormationRule Formation(int formationId, int? navalFormationId, WorldPosition position) =>
        Formations[navalFormationId is int naval && Map.IsWater(position) ? naval : formationId];

    /// <summary>Formation-level permission, independent of personal equipment, health and cooldown.</summary>
    public FormationRule? TacticFormation(UnitState unit) =>
        unit.IsPersonnel || unit.IsEmbedded || !HasDeploymentRanks(unit) || unit.HasLostFormation
            ? null : Formation(unit) is { Tactics: not null } formation ? formation : null;

    public uint FormationCapacity(UnitState unit) => unit.NavalFormationId is int naval
        ? Math.Min(Formations[unit.FormationId!.Value].SoldierCapacity, Formations[naval].SoldierCapacity)
        : Formations[unit.FormationId!.Value].SoldierCapacity;

    public BattleRank Rank(UnitState unit, int officerId)
    {
        if (unit.NavalFormationId is null || !Map.IsWater(unit.Position))
            return unit.MemberPositions.TryGetValue(officerId, out var position) ? position.Rank : BattleRank.Middle;
        return NavalRank(Formation(unit), unit.MemberPositions, officerId);
    }

    private bool HasDeploymentRanks(UnitState unit) =>
        unit.FormationId is int land && !IsFixedFormation(land) && land != UnformedFormationId;

    // Losing formation does not erase the deployment positions used for sniping and capture.
    internal BattleRank? DeploymentRank(UnitState unit, int officerId) =>
        HasDeploymentRanks(unit) ? Rank(unit, officerId) : null;

    internal BattleRank CaptureRank(UnitState unit, int officerId)
    {
        var rank = DeploymentRank(unit, officerId) ?? BattleRank.Middle;
        return unit.HasLostFormation && rank == BattleRank.Rear ? BattleRank.Middle : rank;
    }

    public static BattleRank NavalRank(FormationRule ship, ImmutableDictionary<int, FormationPosition> positions, int officerId)
    {
        if (!positions.TryGetValue(officerId, out var own)) return BattleRank.Middle;
        int slot = 0;
        foreach (var (id, position) in positions)
            if (position.Rank < own.Rank || position.Rank == own.Rank &&
                (position.Column < own.Column || position.Column == own.Column && id < officerId)) slot++;
        return slot < ship.Positions.Length ? ship.Positions[slot].Rank : BattleRank.Middle;
    }

    public Footprint UnitFootprint(UnitState unit, WorldPosition? position = null) => Formation(unit, position).FootprintFor(unit.Soldiers);

    public UnitTravel Travel(UnitState unit) => Travel(unit.FormationId!.Value, unit.NavalFormationId, unit.Soldiers);

    public UnitTravel Travel(int formationId, int? navalFormationId, uint soldiers = 1) => travelProfiles.GetOrAdd(
        (formationId, navalFormationId, Formations[formationId].FootprintFor(soldiers),
            navalFormationId is int naval ? Formations[naval].FootprintFor(soldiers) : default), key =>
    {
        var land = Formations[key.Item1] with { Footprint = key.Item3 };
        if (key.Item2 is not int navalId) return new(Map, land.Footprint, land.TravelMode, land.MovementBudget);
        var naval = Formations[navalId] with { Footprint = key.Item4 };
        // Integer time units preserve fractional progress across shorelines with different speeds.
        int budget = checked((int)TravelBudget(land, naval));
        return new(Map.ForTravel(land, naval, budget),
            new(Math.Max(land.Footprint.Width, naval.Footprint.Width), Math.Max(land.Footprint.Height, naval.Footprint.Height)),
            TravelMode.Land, budget);
    });

    private static long TravelBudget(FormationRule land, FormationRule naval)
    {
        int a = land.MovementBudget, b = naval.MovementBudget;
        while (b != 0) (a, b) = (b, a % b);
        return (long)land.MovementBudget / a * naval.MovementBudget;
    }

    public bool ValidFormationPair(int formationId, int? navalFormationId)
    {
        if (!Formations.TryGetValue(formationId, out var land)) return false;
        if (navalFormationId is null) return true;
        if (land.TravelMode != TravelMode.Land || !Formations.TryGetValue(navalFormationId.Value, out var naval) ||
            naval.TravelMode != TravelMode.Water || land.MovementBudget <= 0 || naval.MovementBudget <= 0) return false;
        long budget = TravelBudget(land, naval);
        if (budget > int.MaxValue) return false;
        long maximum = Math.Max(Map.MaximumStepCost(TravelMode.Land) * (budget / land.MovementBudget),
            Map.MaximumStepCost(TravelMode.Water) * (budget / naval.MovementBudget));
        return budget + maximum - 1 <= int.MaxValue;
    }
}
