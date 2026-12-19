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

/// <summary>One continuing objective. Sources, routes, forecasts and resource reservations are rebuilt each turn.</summary>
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
                Preparation = null,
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
                Preparation = null, ProgressDay = world.Clock.DayNumber - (world.Clock.Day - 1) % 10
            };

        return objective.OwnerId == OpponentId && IsOpen() && (TargetId == ObjectiveId ||
            places.TryGetValue(TargetId, out var approach) && approach.OwnerId == OpponentId) ? this : null;

        bool IsOpen() => OpponentId is not int other || StrategyPlanner.IsOpponent(world, ForceId, other);
    }
}
