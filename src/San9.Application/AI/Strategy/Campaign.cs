using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Application.AI.Military;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Strategy;

public enum CampaignPhase { Preparing, Regrouping, Gathering, Advancing, Besieging, Securing }

/// <summary>Best progress toward the local shortages. Reaching a threshold twice is not progress.</summary>
public sealed record CampaignPreparation(
    [property: JsonRequired] uint RequiredGarrison,
    [property: JsonRequired] int RequiredStaff,
    [property: JsonRequired] uint Mustered,
    [property: JsonRequired] int Staffed,
    [property: JsonRequired] int Morale)
{
    // The balance above this level is supplied by inbound units or the rear.
    [JsonRequired] public uint RecruitUntil { get; init; } = RequiredGarrison;

    internal static CampaignPreparation Require(SettlementState home, int staff, uint garrison, int commanders,
        uint recruit, CampaignPreparation? previous)
    {
        var needs = new CampaignPreparation(garrison, commanders, previous?.Mustered ?? 0, previous?.Staffed ?? 0,
            previous?.Morale ?? 0) { RecruitUntil = recruit == 0 ? 0 : home.Soldiers + recruit };
        return needs.Observe(home, staff);
    }

    internal bool Valid(int rosterSize) => RequiredGarrison > 0 && RecruitUntil <= RequiredGarrison && Mustered <= RequiredGarrison &&
        RequiredStaff >= 1 && RequiredStaff <= rosterSize &&
        Staffed >= 0 && Staffed <= RequiredStaff && Morale is >= 0 and <= MilitaryCriteria.AttackMorale;

    internal CampaignPreparation Observe(SettlementState home, int staff) => this with
    {
        Mustered = Math.Min(RequiredGarrison, Math.Max(Mustered, home.Soldiers)),
        Staffed = Math.Min(RequiredStaff, Math.Max(Staffed, staff)),
        Morale = Math.Min(MilitaryCriteria.AttackMorale, Math.Max(Morale, home.Morale))
    };
}

// A commitment, never a queued game command. Rebuild the formation, route and
// legal deployment against the world on the actual departure turn.
public sealed record CampaignDeparture(int HomeId, uint Soldiers, ImmutableArray<int> OfficerIds,
    long DepartureDay, int MarchDays, WorldPosition? Waypoint);

public sealed record CampaignReserve(int HomeId, uint Soldiers, int CommanderId);

public sealed record Campaign(
    [property: JsonRequired] int ForceId,
    [property: JsonRequired] int CorpsId,
    [property: JsonRequired] int ObjectiveId,
    [property: JsonRequired] int? OpponentId,
    [property: JsonRequired] int TargetId,
    [property: JsonRequired] int BaseId,
    [property: JsonRequired] CampaignPhase Phase,
    [property: JsonRequired] CampaignPreparation? Preparation,
    [property: JsonRequired] long ProgressDay)
{
    [JsonRequired] public ImmutableArray<CampaignDeparture> Pending { get; init; } = [];

    [JsonRequired] public ImmutableArray<int> RallyUnitIds { get; init; } = [];

    [JsonRequired] public ImmutableArray<CampaignReserve> Reserves { get; init; } = [];

    internal Campaign WithDepartures(ImmutableArray<CampaignDeparture> pending, WorldSnapshot world, long firstNewId)
    {
        if (pending.IsEmpty) return this with { Pending = [], RallyUnitIds = [], Reserves = [] };
        // Only orders accepted in this batch join the rendezvous. A screen
        // against another target and unrelated attacks have separate schedules.
        var ids = RallyUnitIds;
        foreach (var unit in world.Units)
            if (unit.Id >= firstNewId && unit.OwnerId == ForceId &&
                unit.Order is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == TargetId)
                ids = ids.Add(unit.Id);
        return this with { Pending = pending, RallyUnitIds = ids };
    }

    internal bool Preparing => Phase is CampaignPhase.Preparing or CampaignPhase.Regrouping or CampaignPhase.Gathering;

    internal bool Underway => Phase is CampaignPhase.Advancing or CampaignPhase.Besieging;

    internal Campaign? FollowOrders(WorldSnapshot world, CorpsState command)
    {
        bool advancing = false;
        foreach (var unit in world.Units)
        {
            // A local interception can temporarily replace the effective order.
            if (unit.OwnerId != ForceId || !command.Includes(unit.CorpsId) || !MilitaryCriteria.Active(unit) ||
                unit.HasForcedReturn || unit.Order is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
                order.SettlementId != TargetId) continue;
            advancing = true;
            if (unit.ContactTarget is { IsSettlement: true } contact && contact.Id == TargetId)
                return this with { Phase = CampaignPhase.Besieging, ProgressDay = world.Clock.DayNumber };
        }
        return advancing ? this with { Phase = CampaignPhase.Advancing, ProgressDay = world.Clock.DayNumber } : null;
    }

    internal bool WellFormed(WorldSnapshot world) =>
        !Pending.IsDefault && !RallyUnitIds.IsDefault && Pending.IsEmpty == RallyUnitIds.IsEmpty &&
        !Reserves.IsDefault && (Pending.IsEmpty ? Reserves.IsEmpty : Underway && Pending.Length <= world.Officers.Count &&
            Reserves.Length <= world.Officers.Count && Reserves.All(r => r is not null && r.HomeId != TargetId &&
                world.Settlements.Any(s => s.Id == r.HomeId && r.Soldiers > 0 && r.Soldiers <= s.SoldierCapacity) &&
                world.Officers.Any(o => o.Id == r.CommanderId)) &&
            RallyUnitIds.All(id => id >= 0 && id < world.Simulation.NextUnitId) &&
            RallyUnitIds.Distinct().Count() == RallyUnitIds.Length &&
            Pending.All(p => p is not null && p.HomeId != TargetId &&
                world.Settlements.Any(s => s.Id == p.HomeId && p.Soldiers > 0 && p.Soldiers <= s.SoldierCapacity) &&
                p.MarchDays > 0 && p.DepartureDay >= world.Simulation.Started.DayNumber &&
                p.DepartureDay <= (long)world.Clock.DayNumber + int.MaxValue && !p.OfficerIds.IsDefaultOrEmpty &&
                p.OfficerIds.Length <= 5 && p.OfficerIds.All(id => world.Officers.Any(o => o.Id == id))) &&
            Pending.SelectMany(p => p.OfficerIds).Concat(Reserves.Select(r => r.CommanderId)).Distinct().Count() ==
                Pending.Sum(p => p.OfficerIds.Length) + Reserves.Length) &&
        ForceId >= 0 && CorpsId >= 0 && ObjectiveId >= 0 && OpponentId is not < 0 &&
        OpponentId != ForceId && TargetId >= 0 && BaseId >= 0 && Enum.IsDefined(Phase) &&
        (Phase == CampaignPhase.Securing ? BaseId == ObjectiveId && TargetId == ObjectiveId : BaseId != ObjectiveId) &&
        (Phase == CampaignPhase.Securing || BaseId != TargetId) && (Preparation is null || Preparation.Valid(world.Officers.Count) &&
            Phase is CampaignPhase.Preparing or CampaignPhase.Gathering) &&
        (Phase != CampaignPhase.Gathering || Preparation is not null) &&
        (Phase != CampaignPhase.Regrouping || TargetId == ObjectiveId) &&
        ProgressDay >= world.Simulation.Started.DayNumber && ProgressDay <= world.Clock.DayNumber && ProgressDay % 10 == 0;

    internal Campaign? Reconcile(WorldSnapshot world, IReadOnlyDictionary<int, CorpsState> corps,
        IReadOnlyDictionary<int, SettlementState> places)
    {
        if (!corps.TryGetValue(CorpsId, out var command) || command.OwnerId != ForceId ||
            command.Delegation is DomesticDelegation || !places.TryGetValue(ObjectiveId, out var objective)) return null;
        if (objective.OwnerId == ForceId)
        {
            if (!command.Includes(objective.CorpsId) || !objective.CanHostPersons) return null;
            return Phase == CampaignPhase.Securing ? this : this with
            {
                Phase = CampaignPhase.Securing, BaseId = ObjectiveId, TargetId = ObjectiveId,
                Preparation = null, Pending = [], RallyUnitIds = [], Reserves = [],
                ProgressDay = world.Clock.DayNumber - (world.Clock.Day - 1) % 10
            };
        }
        if (Phase == CampaignPhase.Securing || !places.TryGetValue(BaseId, out var home) ||
            home.OwnerId != ForceId || !command.Includes(home.CorpsId) ||
            command.Delegation is CaptureSettlementDelegation capture && capture.SettlementId != ObjectiveId ||
            command.Delegation is DefeatForceDelegation defeat && defeat.ForceId != objective.OwnerId) return null;

        // Taking the last hostile city can leave its passes unowned. We may
        // claim one, but never inherit an order to attack an unrelated new owner.
        if (TargetId != ObjectiveId && places.TryGetValue(TargetId, out var step) && step.OwnerId == ForceId &&
            command.Includes(step.CorpsId) && (objective.OwnerId == OpponentId && IsOpen() ||
                objective.OwnerId is null && world.Forces.Any(f => f.Id == OpponentId && f.IsEliminated)))
            return this with
            {
                Phase = step.CanHostPersons ? CampaignPhase.Regrouping : CampaignPhase.Preparing,
                TargetId = ObjectiveId, OpponentId = objective.OwnerId, BaseId = step.CanHostPersons ? step.Id : BaseId,
                Preparation = null, Pending = [], RallyUnitIds = [], Reserves = [], ProgressDay = world.Clock.DayNumber - (world.Clock.Day - 1) % 10
            };

        return objective.OwnerId == OpponentId && IsOpen() && (TargetId == ObjectiveId ||
            places.TryGetValue(TargetId, out var approach) && approach.OwnerId == OpponentId) ? this : null;

        bool IsOpen() => OpponentId is not int other || StrategyPlanner.IsOpponent(world, ForceId, other);
    }
}
