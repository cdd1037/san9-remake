using System.Collections.Immutable;
using San9.Application.AI.Domestic;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Planning;

// A priority for the current command phase. Only the campaign that led to it
// survives a change of turn. The reserve always consists of real troops at home.
internal sealed record DefensePriority(int PlaceId, int? ThreatId, long Shortage, bool Attacked,
    int? ReserveId, long Reserve, int? CommanderId = null);

internal enum SupportPriority { Routine, Reserve, Exposed, Securing, Muster, Attacked }

internal readonly record struct MilitaryPriorities(int CorpsId, ImmutableArray<Campaign> Campaigns,
    IReadOnlyList<DefensePriority>? Defenses, IReadOnlyList<UnitState>? Units = null)
{
    internal uint? RecruitLimit(DomesticSettlementObservation site, long extraRations)
    {
        if (Defenses?.Any(d => d.PlaceId == site.Id && d.Attacked) == true) return null;
        uint? limit = LocalShortage(site);
        if (!site.ConsumesFood || limit == 0 || extraRations == long.MaxValue) return limit;
        uint maximum = Math.Min(site.DraftPopulation, site.SoldierCapacity - Math.Min(site.SoldierCapacity, site.Soldiers));
        uint available = FoodSupplyForecast.SustainableRecruitment(site.Soldiers, site.Wounded, maximum, 1, extraRations);
        return available < maximum ? Math.Min(available, limit ?? maximum) : limit;
    }

    private uint? LocalShortage(DomesticSettlementObservation site)
    {
        if (Campaigns.IsDefaultOrEmpty) return null;
        foreach (var plan in Campaigns)
        {
            if (plan.CorpsId != CorpsId || plan.BaseId != site.Id || plan.Preparation is not { } goal) continue;
            long incoming = 0;
            foreach (var unit in Units ?? [])
                if (unit.OwnerId == plan.ForceId && !unit.IsEmbedded && !unit.IsPersonnel &&
                    unit.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport } order &&
                    order.SettlementId == site.Id) incoming += unit.Soldiers;
            return (uint)Math.Max(0, Math.Min(goal.RecruitUntil, goal.RequiredGarrison - incoming) - site.Soldiers);
        }
        return null;
    }

    internal SupportPriority At(int id, DomesticActivity? work = null)
    {
        if (work is not (null or DomesticActivity.Recruit or DomesticActivity.Train or DomesticActivity.Repair))
            return SupportPriority.Routine;
        var defense = Defenses?.FirstOrDefault(d => d.PlaceId == id);
        if (defense is { Attacked: true }) return SupportPriority.Attacked;
        if (!Campaigns.IsDefaultOrEmpty)
            foreach (var plan in Campaigns)
            {
                if (plan.CorpsId != CorpsId || plan.BaseId != id) continue;
                if (plan.Preparing && work != DomesticActivity.Repair) return SupportPriority.Muster;
                if (plan.Phase == CampaignPhase.Securing) return SupportPriority.Securing;
            }
        if (defense is not null) return SupportPriority.Exposed;
        return Defenses?.Any(d => d.ReserveId == id) == true ? SupportPriority.Reserve : SupportPriority.Routine;
    }

    internal (int Minimum, bool Commanders) StaffingAt(int id)
    {
        int minimum = 0;
        bool commanders = false;
        foreach (var defense in Defenses ?? [])
        {
            if (defense.PlaceId == id) minimum = Math.Max(minimum, defense.Attacked ? 2 : 1);
            if (defense.ReserveId == id) minimum = 2;
        }
        if (!Campaigns.IsDefaultOrEmpty)
            foreach (var plan in Campaigns)
            {
                if (plan.CorpsId != CorpsId || plan.BaseId != id) continue;
                if (plan.Preparing)
                {
                    minimum = Math.Max(minimum, plan.Preparation?.RequiredStaff ?? 2);
                    commanders |= plan.Preparation is not null;
                }
                if (plan.Phase == CampaignPhase.Securing) minimum = Math.Max(minimum, 1);
            }
        return (minimum, commanders);
    }
}
