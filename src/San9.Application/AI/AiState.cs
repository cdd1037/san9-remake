using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

public sealed record AiForceState(int ForceId, long SchedulingKey);
public enum AiTargetSource { Autonomous, Delegation, Alliance, Campaign }

public sealed record AiCorpsState(int CorpsId, int? TargetForceId = null, int? TargetSettlementId = null)
{
    [JsonRequired] public AiTargetSource? Source { get; init; } = TargetSettlementId.HasValue
        ? AiTargetSource.Delegation : TargetForceId.HasValue ? AiTargetSource.Autonomous : null;

    internal bool WellFormed() => (TargetForceId, TargetSettlementId, Source) switch
    {
        (null, null, null) => true,
        (>= 0, null, { } source) => Enum.IsDefined(source),
        (null, >= 0, AiTargetSource.Delegation) => true,
        _ => false
    };
}
public sealed partial record AiState
{
    public const string CurrentVersion = "campaign-v7";
    // Unstable boundaries cannot be saved. The immutable cursor is copied with the session transaction.
    [JsonIgnore] internal AiContinuation? Continuation { get; init; }
    [JsonRequired] public string Version { get; init; } = CurrentVersion;
    [JsonRequired] public AiDefinition Policy { get; init; } = AiDefinition.Default;
    [JsonRequired] public GameClock? PreparedClock { get; init; }
    [JsonRequired] public GameClock? RankedClock { get; init; }
    [JsonRequired] public ImmutableArray<AiForceState> Forces { get; init; } = [];
    /// <summary>Full rank order, highest first. Position is the stable snapshot rank, not current prestige.</summary>
    [JsonRequired] public ImmutableArray<int> DiplomaticOrder { get; init; } = [];
    [JsonRequired] public ImmutableArray<AiCorpsState> Corps { get; init; } = [];
    [JsonRequired] public long NextSchedulingKey { get; init; }

    internal static AiState Create(ScenarioInitialState content)
    {
        long next = content.Forces.Select(f => f.AutomaticSchedulingKey ?? -1).DefaultIfEmpty(-1).Max() + 1;
        var forces = content.Forces.OrderBy(f => f.Id).Select(f => new AiForceState(f.Id,
            f.AutomaticSchedulingKey ?? checked(next++))).ToImmutableArray();
        return new() { Policy = content.AiPolicy, Forces = forces, NextSchedulingKey = next };
    }

    internal AiState Reconcile(WorldSnapshot world, bool reviewCampaigns = false, StrategicGeography? geography = null,
        WorldSnapshot? previous = null, IReadOnlyList<DomainEvent>? events = null)
    {
        long next = NextSchedulingKey;
        var known = Forces.Select(f => f.ForceId).ToHashSet();
        var corps = world.Corps.ToDictionary(c => c.Id);
        var forces = world.Forces.Where(f => !f.IsDormant && !f.IsEliminated).Select(f => f.Id).ToHashSet();
        var places = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed).ToDictionary(s => s.Id);
        // A target may even change hands twice in one advance and end under the original owner.
        HashSet<int>? transferred = null;
        if (Corps.Any(c => c.TargetSettlementId.HasValue))
        {
            if (previous is not null && previous.Settlements != world.Settlements)
                transferred = previous.Settlements.Where(s => places.TryGetValue(s.Id, out var now) && now.OwnerId != s.OwnerId)
                    .Select(s => s.Id).ToHashSet();
            foreach (var change in events ?? [])
                if (TransferredSettlementId(change) is int id) (transferred ??= []).Add(id);
        }
        AiCorpsState ReconcileCorps(AiCorpsState state)
        {
            int owner = corps[state.CorpsId].OwnerId;
            bool invalidForce = state.TargetForceId is int target && (target == owner || !forces.Contains(target));
            bool invalidPlace = state.TargetSettlementId is int place &&
                (!places.TryGetValue(place, out var settlement) || settlement.OwnerId == owner || transferred?.Contains(place) == true);
            return invalidForce || invalidPlace ? new(state.CorpsId) : state;
        }
        var current = this with
        {
            Forces = Forces.AddRange(world.Forces.Where(f => !known.Contains(f.Id))
                .Select(f => new AiForceState(f.Id, checked(next++)))),
            NextSchedulingKey = next,
            RecentDiplomacy = RecentDiplomacy.RemoveAll(v => !forces.Contains(v.SenderId) ||
                !forces.Contains(v.RecipientId) || v.Expired(world.Clock)),
            Corps = Corps.Where(c => corps.ContainsKey(c.CorpsId)).Select(ReconcileCorps).ToImmutableArray(),
            Campaigns = Campaigns.IsEmpty ? Campaigns : Campaigns.Where(c => forces.Contains(c.ForceId))
                .Select(c => c.Reconcile(world, corps, places)).OfType<Campaign>().ToImmutableArray(),
        };
        return reviewCampaigns ? current.ReviewCampaigns(world, corps, places, geography) : current;
    }

    private static int? TransferredSettlementId(DomainEvent change) => change switch
    {
        SettlementCapturedEvent capture => capture.SettlementId,
        SettlementTransferredEvent transfer => transfer.SettlementId,
        PersonnelTerritoryTransferredEvent defection => defection.PlaceId,
        CityIndependenceEvent independence => independence.SettlementId,
        ForceFoundedEvent founding => founding.SettlementId,
        _ => null
    };

    internal AiState Restore(WorldSnapshot world, ScenarioInitialState content)
    {
        if (Version != CurrentVersion || Policy is null || Forces.IsDefault || Corps.IsDefault || DiplomaticOrder.IsDefault ||
            Forces.Any(f => f is null) || Corps.Any(c => c is null) ||
            RecentDiplomacy.IsDefault || RecentDiplomacy.Any(v => v is null || !v.Valid(world)) ||
            RecentDiplomacy.DistinctBy(v => (v.Work, v.SenderId, v.RecipientId)).Count() != RecentDiplomacy.Length ||
            Campaigns.IsDefault || Campaigns.Any(c => c is null || !c.WellFormed(world)) ||
            Campaigns.DistinctBy(c => (c.CorpsId, c.ObjectiveId)).Count() != Campaigns.Length ||
            Forces.Select(f => f.ForceId).Distinct().Count() != Forces.Length || Forces.Select(f => f.SchedulingKey).Distinct().Count() != Forces.Length ||
            Forces.Any(f => !world.Forces.Any(w => w.Id == f.ForceId) || f.SchedulingKey < 0 || f.SchedulingKey >= NextSchedulingKey) ||
            world.Forces.Any(f => !Forces.Any(w => w.ForceId == f.Id)) ||
            Corps.Select(c => c.CorpsId).Distinct().Count() != Corps.Length ||
            Corps.Any(c => c.CorpsId < 0 || !c.WellFormed()) ||
            DiplomaticOrder.Distinct().Count() != DiplomaticOrder.Length || DiplomaticOrder.Any(id => !world.Forces.Any(f => f.Id == id)) ||
            PreparedClock is { } p && (!p.IsXunBoundary || p.DayNumber > world.Clock.DayNumber) ||
            RankedClock is { } r && (!r.IsXunBoundary || r.DayNumber > world.Clock.DayNumber) ||
            RankedClock is null && !DiplomaticOrder.IsEmpty)
            throw new ArgumentException("Invalid AI state.");
        try
        {
            Policy.ValidateStructure();
            if (Policy.Military is null) throw new InvalidDataException("Missing saved military policy.");
            Policy.Military.ValidateStructure();
            var people = world.Officers.Select(o => o.Id).ToHashSet();
            var formations = content.Military?.Formations.ToDictionary(f => f.Id) ?? [];
            var facilities = content.Military?.Facilities.Select(f => f.Id).ToHashSet() ?? [];
            var terrains = content.Military?.Terrains.Select(t => t.Id).ToHashSet() ?? [];
            bool IsLand(int id) => formations.TryGetValue(id, out var formation) && formation.TravelMode == TravelMode.Land;
            bool IsWater(int id) => formations.TryGetValue(id, out var formation) && formation.TravelMode == TravelMode.Water;
            var military = Policy.Military;
            // Saved numeric strategy parameters remain authoritative; stale optional references
            // are removed without discarding force scheduling, rank order or valid strategies.
            var restoredPolicy = Policy with
            {
                DiplomacyFacilityPriorities = Policy.DiplomacyFacilityPriorities.Where(p => facilities.Contains(p.Key)).ToImmutableDictionary(),
                Military = military with
                {
                    Formations = military.Formations.Where(p => IsLand(p.Value)).ToImmutableDictionary(),
                    NavalPriority = military.NavalPriority.Where(IsWater).ToImmutableArray(),
                    OrdinaryFacilityIds = military.OrdinaryFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    AggressiveRulerIds = military.AggressiveRulerIds.Where(people.Contains).ToImmutableArray(),
                    FortifiedFacilityIds = military.FortifiedFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    RouteObstacleFacilityIds = military.RouteObstacleFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    SlowTerrainIds = military.SlowTerrainIds.Where(terrains.Contains).ToImmutableArray(),
                    FrontierFacilityReserves = military.FrontierFacilityReserves.Where(p => facilities.Contains(p.Key)).ToImmutableDictionary(),
                    HarborReliefTacticId = military.HarborReliefTacticId is int tactic &&
                        content.Military?.Tactics.Any(t => t.Id == tactic) == true ? tactic : null
                }
            };
            return (this with { Policy = restoredPolicy }).Reconcile(world);
        }
        catch (InvalidDataException error) { throw new ArgumentException("Invalid saved AI policy.", error); }
    }
}

internal sealed record AiContinuation(ControlSeat Seat, ImmutableArray<int> Queue,
    int WorkIndex, bool Prepared, ulong RandomState, ImmutableDictionary<int, long> Quotas,
    PrisonerProgress? Prisoners)
{
    internal ImmutableHashSet<int> AbandonedTargets { get; init; } = [];
    internal RequestAllocation? RequestAllocation { get; init; }
    internal int RemainingTransfers { get; init; }
}
