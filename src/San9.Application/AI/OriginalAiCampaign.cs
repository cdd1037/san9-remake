using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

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

    internal bool Valid => RequiredGarrison > 0 && RecruitUntil <= RequiredGarrison && Mustered <= RequiredGarrison &&
        RequiredStaff is >= 1 and <= 2 * OriginalAiMilitary.MaximumWaveSize + 2 &&
        Staffed >= 0 && Staffed <= RequiredStaff && Morale is >= 0 and <= OriginalAiMilitary.AttackMorale;

    internal CampaignPreparation Observe(SettlementState home, int staff) => this with
    {
        Mustered = Math.Min(RequiredGarrison, Math.Max(Mustered, home.Soldiers)),
        Staffed = Math.Min(RequiredStaff, Math.Max(Staffed, staff)),
        Morale = Math.Min(OriginalAiMilitary.AttackMorale, Math.Max(Morale, home.Morale))
    };
}

/// <summary>One continuing objective. Sources, routes, forecasts and resource reservations are rebuilt each turn.</summary>
public sealed record OriginalAiCampaign(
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

    internal OriginalAiCampaign? FollowOrders(WorldSnapshot world, CorpsState command)
    {
        bool advancing = false;
        foreach (var unit in world.Units)
        {
            // A local interception can temporarily replace the effective order.
            if (unit.OwnerId != ForceId || !command.Includes(unit.CorpsId) || !OriginalAiMilitary.Active(unit) ||
                unit.HasForcedReturn || unit.Order is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
                order.SettlementId != TargetId) continue;
            advancing = true;
            if (unit.ContactTarget is { IsSettlement: true } contact && contact.Id == TargetId)
                return this with { Phase = CampaignPhase.Besieging, ProgressDay = world.Clock.DayNumber };
        }
        return advancing ? this with { Phase = CampaignPhase.Advancing, ProgressDay = world.Clock.DayNumber } : null;
    }

    internal bool WellFormed(long start, long today) =>
        ForceId >= 0 && CorpsId >= 0 && ObjectiveId >= 0 && OpponentId is not < 0 &&
        OpponentId != ForceId && TargetId >= 0 && BaseId >= 0 && Enum.IsDefined(Phase) &&
        (Phase == CampaignPhase.Securing ? BaseId == ObjectiveId && TargetId == ObjectiveId : BaseId != ObjectiveId) &&
        (Phase == CampaignPhase.Securing || BaseId != TargetId) && (Preparation is null || Preparation.Valid &&
            Phase is CampaignPhase.Preparing or CampaignPhase.Gathering) &&
        (Phase != CampaignPhase.Gathering || Preparation is not null) &&
        (Phase != CampaignPhase.Regrouping || TargetId == ObjectiveId) &&
        ProgressDay >= start && ProgressDay <= today && ProgressDay % 10 == 0;

    internal OriginalAiCampaign? Reconcile(WorldSnapshot world, IReadOnlyDictionary<int, CorpsState> corps,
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

        bool IsOpen() => OpponentId is not int other || OriginalAiStrategy.IsOpponent(world, ForceId, other);
    }
}

public sealed partial record OriginalAiState
{
    [JsonRequired] public ImmutableArray<OriginalAiCampaign> Campaigns { get; init; } = [];

    // Run once per xun, even when a domestic batch or calendar gate skips Attack.
    // Only live commitments may drive next turn's strategy, staffing or supply.
    private OriginalAiState ReviewCampaigns(WorldSnapshot world, IReadOnlyDictionary<int, CorpsState> commands,
        IReadOnlyDictionary<int, SettlementState> places, OriginalAiGeography? geography)
    {
        if (Campaigns.IsEmpty) return this;
        var orders = world.Units.Where(u => OriginalAiMilitary.Active(u) && u.Soldiers > 0 &&
            u.EffectiveOrder?.SettlementId is not null).ToLookup(u => u.EffectiveOrder!.SettlementId!.Value);
        Dictionary<int, int>? residents = null;
        int CountStaff(int id) => (residents ??= OriginalAiStaffing.ResidentCounts(world, places)).GetValueOrDefault(id);
        var next = ImmutableArray.CreateBuilder<OriginalAiCampaign>();
        foreach (var plan in Campaigns)
        {
            var home = places[plan.BaseId];
            if (plan.Phase == CampaignPhase.Securing)
            {
                bool attacked = orders[home.Id].Any(u => u.OwnerId != plan.ForceId &&
                    u.EffectiveOrder!.Kind == MilitaryOrderKind.AttackSettlement);
                if (!attacked && OriginalAiMilitary.Stabilized(home)) continue;
                if (!attacked && home.Kind == SettlementKind.Facility &&
                    (home.Soldiers == 0 || geography?.Frontier(home.Id, plan.ForceId) == false) &&
                    !orders[home.Id].Any(u => u.OwnerId == plan.ForceId &&
                        u.EffectiveOrder!.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport)) continue;
                next.Add(plan);
                continue;
            }
            if (plan.Phase == CampaignPhase.Regrouping)
            {
                // Training after a capture is local work. It does not compete for a supply convoy.
                bool train = home.Morale < OriginalAiMilitary.AttackMorale && home.Soldiers >= OriginalAiMilitary.MinimumAttack(home) &&
                    home.CanHostPersons && home.Durability > 0 && !orders[home.Id].Any(u =>
                        u.OwnerId != plan.ForceId && u.EffectiveOrder!.Kind == MilitaryOrderKind.AttackSettlement);
                next.Add(train ? plan : plan with { Phase = CampaignPhase.Preparing,
                    ProgressDay = world.Clock.DayNumber });
                continue;
            }
            if (plan.Preparing)
            {
                var previous = plan.Preparation;
                var progress = previous?.Observe(home, previous.Staffed < previous.RequiredStaff ? CountStaff(home.Id) : previous.Staffed);
                bool gathering = progress is not null && home.Soldiers < progress.RequiredGarrison &&
                    orders[home.Id].Any(u => u.OwnerId == plan.ForceId &&
                        u.EffectiveOrder!.Kind is MilitaryOrderKind.Return or MilitaryOrderKind.Transport);
                next.Add(plan with
                {
                    Phase = gathering ? CampaignPhase.Gathering : CampaignPhase.Preparing, Preparation = progress,
                    ProgressDay = progress != previous ? world.Clock.DayNumber : plan.ProgressDay
                });
                continue;
            }
            if (plan.FollowOrders(world, commands[plan.CorpsId]) is { } underway) next.Add(underway);
        }
        return this with { Campaigns = next.ToImmutable() };
    }

    internal OriginalAiState WithCampaigns(int corpsId, ImmutableArray<OriginalAiCampaign> next)
    {
        if (next.IsEmpty && !Campaigns.Any(c => c.CorpsId == corpsId)) return this;
        // Keep the planner's order within a command. Settlement ids do not define priority.
        return this with { Campaigns = Campaigns.Where(c => c.CorpsId != corpsId).Concat(next)
            .OrderBy(c => c.CorpsId).ToImmutableArray() };
    }
}
