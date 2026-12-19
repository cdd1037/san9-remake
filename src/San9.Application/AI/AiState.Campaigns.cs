using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Application.AI.Military;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

public sealed partial record AiState
{
    [JsonRequired] public ImmutableArray<Campaign> Campaigns { get; init; } = [];

    internal HashSet<int>? ReservedOfficers(int corpsId)
    {
        HashSet<int>? reserved = null;
        foreach (var plan in Campaigns)
        {
            if (plan.CorpsId != corpsId) continue;
            foreach (var departure in plan.Pending) (reserved ??= []).UnionWith(departure.OfficerIds);
            foreach (var reserve in plan.Reserves) (reserved ??= []).Add(reserve.CommanderId);
        }
        return reserved;
    }

    // Run once per xun, even when a domestic batch or calendar gate skips Attack.
    // Only live commitments may drive next turn's strategy, staffing or supply.
    private AiState ReviewCampaigns(WorldSnapshot world, IReadOnlyDictionary<int, CorpsState> commands,
        IReadOnlyDictionary<int, SettlementState> places, StrategicGeography? geography)
    {
        if (Campaigns.IsEmpty) return this;
        var orders = world.Units.Where(u => MilitaryCriteria.Active(u) && u.Soldiers > 0 &&
            u.EffectiveOrder?.SettlementId is not null).ToLookup(u => u.EffectiveOrder!.SettlementId!.Value);
        Dictionary<int, int>? residents = null;
        int CountStaff(int id) => (residents ??= Staffing.ResidentCounts(world, places)).GetValueOrDefault(id);
        var next = ImmutableArray.CreateBuilder<Campaign>();
        foreach (var plan in Campaigns)
        {
            var home = places[plan.BaseId];
            if (plan.Phase == CampaignPhase.Securing)
            {
                bool attacked = orders[home.Id].Any(u => u.OwnerId != plan.ForceId &&
                    u.EffectiveOrder!.Kind == MilitaryOrderKind.AttackSettlement);
                if (!attacked && MilitaryCriteria.Stabilized(home)) continue;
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
                bool train = home.Morale < MilitaryCriteria.AttackMorale && home.Soldiers >= MilitaryCriteria.MinimumAttack(home) &&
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

    internal AiState WithCampaigns(int corpsId, ImmutableArray<Campaign> next)
    {
        if (next.IsEmpty && !Campaigns.Any(c => c.CorpsId == corpsId)) return this;
        // Keep the planner's order within a command. Settlement ids do not define priority.
        return this with { Campaigns = Campaigns.Where(c => c.CorpsId != corpsId).Concat(next)
            .OrderBy(c => c.CorpsId).ToImmutableArray() };
    }
}
