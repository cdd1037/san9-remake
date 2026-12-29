using System.Collections.Immutable;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Strategy;

/// <summary>Strategy preparation from public force facts, direct-corps aggregates and declared geography.</summary>
internal static class StrategyPlanner
{
    internal static bool IsOpponent(WorldSnapshot world, int owner, int target)
    {
        if (target == owner || !world.Forces.Any(f => f.Id == target && !f.IsDormant && !f.IsEliminated && !f.IsBarbarian)) return false;
        var alliance = world.Simulation.Alliance;
        if (alliance?.MemberForceIds.Contains(owner) == true)
        {
            if (alliance.TargetForceId == target) return true;
            if (alliance.MemberForceIds.Contains(target)) return false;
        }
        if (world.Simulation.AttackRequests.Any(r => r.RequestedForceId == owner && r.RequesterForceId == target ||
            r.RequestedForceId == target && r.RequesterForceId == owner)) return false;
        return Relation(world, owner, target) / 20 < 3;
    }

    // Explicit orders select a single opponent. General orders can fall back to other eligible opponents.
    internal static IEnumerable<int> MissionOpponents(WorldSnapshot world, CorpsState corps,
        AiCorpsState strategy, StrategicGeography geography, bool requireBorder = false)
    {
        int owner = corps.OwnerId;
        if (corps.Delegation is DomesticDelegation) yield break;
        int? SettlementOwner(int id) => world.Settlements.FirstOrDefault(s =>
            s.Id == id && !s.IsDestroyed && !s.IsDormant)?.OwnerId;
        int? preferred = corps.Delegation switch
        {
            DefeatForceDelegation force => force.ForceId,
            CaptureSettlementDelegation place => SettlementOwner(place.SettlementId),
            _ => strategy.TargetSettlementId is int id ? SettlementOwner(id) : strategy.TargetForceId
        };
        bool localOnly = requireBorder && corps.Delegation is GeneralDelegation;
        HashSet<int?>? neighbors = null;
        bool Borders(int id)
        {
            neighbors ??= world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed &&
                    s.OwnerId == owner && corps.Includes(s.CorpsId))
                .SelectMany(s => geography.Neighbors(s.Id)).Select(n => n.OwnerId).ToHashSet();
            return neighbors.Contains(id);
        }
        bool Eligible(int id) => (!localOnly || Borders(id)) && IsOpponent(world, owner, id);
        if (preferred is int first && Eligible(first)) yield return first;
        if (corps.Delegation is not GeneralDelegation) yield break;

        foreach (var force in world.Forces.Where(f => f.Id != preferred && Eligible(f.Id))
            .OrderByDescending(f => Borders(f.Id))
            .ThenBy(f => Relation(world, owner, f.Id)).ThenBy(f => f.Id))
            yield return force.Id;
    }

    internal static int Relation(WorldSnapshot world, int from, int to) => world.Relations.FirstOrDefault(r =>
        r.FirstId == Math.Min(from, to) && r.SecondId == Math.Max(from, to))?.Value ?? 50;

    internal static AiState PrepareGlobal(WorldSnapshot world, AiState state, StrategicGeography? geography = null)
    {
        state = state.Reconcile(world, reviewCampaigns: state.PreparedClock != world.Clock, geography);
        if (state.PreparedClock == world.Clock) return state;
        bool refresh = state.RankedClock is null || world.Clock.CycleDay(45) < 10;
        if (!refresh) return state with { PreparedClock = world.Clock };

        // Keep world order on tied prestige and retain the snapshot until the next ranking date.
        var order = world.Forces.Where(f => !f.IsDormant && !f.IsEliminated)
            .OrderByDescending(f => f.Trust).Select(f => f.Id).ToImmutableArray();
        return state with { PreparedClock = world.Clock, RankedClock = world.Clock, DiplomaticOrder = order };
    }

    internal static AiCorpsState PrepareCorps(WorldSnapshot world, CorpsState corps, AiState state,
        StrategicGeography geography, AiRandom random)
    {
        var none = new AiCorpsState(corps.Id);
        var owner = world.Forces.Single(f => f.Id == corps.OwnerId);
        var valid = world.Forces.Where(f => !f.IsDormant && !f.IsEliminated).ToArray();
        bool Valid(int id) => valid.Any(f => f.Id == id);
        var direct = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.OwnerId == corps.OwnerId &&
            corps.Includes(s.CorpsId)).ToArray();
        bool Player(int id) => world.Simulation.Controls.Any(c => c.ForceId == id && c.ControllerId == "player");
        int Relation(int from, int to) => StrategyPlanner.Relation(world, from, to);
        bool AllianceMember(int id) => world.Simulation.Alliance?.MemberForceIds.Contains(id) == true;
        bool Opponent(int id) => IsOpponent(world, owner.Id, id);
        var neighbors = direct.SelectMany(s => geography.Neighbors(s.Id)).Select(p => p.OwnerId).OfType<int>()
            .Where(Opponent).Distinct().ToArray();
        int? allianceTarget = AllianceMember(owner.Id) && world.Simulation.Alliance is { } alliance && Valid(alliance.TargetForceId)
            ? alliance.TargetForceId : null;
        // A preference ranks objectives. Permissions and local needs are evaluated
        // independently. A diplomatic promise never becomes a persistent directive.
        if (!owner.IsBarbarian)
        {
            switch (corps.Delegation)
            {
                case DomesticDelegation: return none;
                case DefeatForceDelegation target when Valid(target.ForceId) && target.ForceId != owner.Id:
                    return new(corps.Id, target.ForceId) { Source = AiTargetSource.Delegation };
                case CaptureSettlementDelegation target when world.Settlements.Any(s => s.Id == target.SettlementId && !s.IsDormant && !s.IsDestroyed && s.OwnerId != owner.Id):
                    return new(corps.Id, TargetSettlementId: target.SettlementId);
            }
            if (allianceTarget is int ally) return new(corps.Id, ally) { Source = AiTargetSource.Alliance };
        }

        if (!owner.IsBarbarian && corps.Delegation is GeneralDelegation &&
            state.Campaigns.Where(c => c.CorpsId == corps.Id && c.Phase != CampaignPhase.Securing &&
                (c.OpponentId is not int foe || Opponent(foe))).MaxBy(c => c.Phase) is { } campaign)
        {
            if (campaign.Phase == CampaignPhase.Preparing && campaign.ProgressDay < world.Clock.DayNumber - 10)
                return none;
            return campaign.OpponentId is int enemy ? new(corps.Id, enemy) { Source = AiTargetSource.Campaign } : none;
        }
        var previous = state.Corps.FirstOrDefault(c => c.CorpsId == corps.Id);
        if (corps.Delegation is GeneralDelegation &&
            previous is { Source: AiTargetSource.Autonomous, TargetForceId: int prior } && Opponent(prior) &&
            !valid.Any(f => Relation(f.Id, owner.Id) / 20 < Relation(prior, owner.Id) / 20) && !random.Percent(8))
            return previous;

        int Classify(int target)
        {
            int value = Relation(target, owner.Id);
            if (!Opponent(target)) return Math.Max(value / 20, 3);
            int ambition = world.Officers.FirstOrDefault(o => o.Id == corps.LeaderId)?.Ambition ?? 0;
            return Math.Min(4, Math.Max(0, value - ambition - random.Next(ambition) - (Player(target) ? 10 : 0)) / 20);
        }
        if (owner.IsBarbarian)
        {
            if (neighbors.OrderBy(id => Relation(owner.Id, id)).Select(id => (int?)id).FirstOrDefault() is not int target)
                return none;
            int band = Relation(owner.Id, target) / 20 + (Player(target) ? 0 : 1);
            return band <= 1 || band == 2 && random.Percent(5 * Math.Max(0, 60 - Relation(owner.Id, target)))
                ? new(corps.Id, target) : none;
        }
        if (!direct.Any(s => geography.Frontier(s.Id, owner.Id))) return none;
        var regular = valid.Where(f => !f.IsBarbarian).ToArray();
        if (regular.Length == 2 && regular.FirstOrDefault(f => f.Id != owner.Id) is { } other)
            return Classify(other.Id) <= 2 ? new(corps.Id, other.Id) : none;
        var nearCities = direct.Where(s => geography.Priority(s.Id, owner.Id))
            .Select(s => geography.Places.FirstOrDefault(p => p.Id == s.Id)).OfType<StrategicGeography.Place>()
            .SelectMany(p => geography.NearbyCities(p.CityId)).Distinct().ToHashSet();
        var nearby = geography.Places.Where(p => nearCities.Contains(p.CityId)).ToArray();
        var counts = nearby.Where(p => p.OwnerId is int id && id != owner.Id && Valid(id)).GroupBy(p => p.OwnerId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());
        // Missing region statistics do not justify a preferred opponent.
        if (counts.Count == 0 || !nearby.Any(p => p.ProvinceId is not null && p.OwnerId is int id && id != owner.Id) || neighbors.Length == 0)
            return none;
        int Rank(int id)
        {
            int index = state.DiplomaticOrder.IndexOf(id);
            return index < 0 ? 0 : state.DiplomaticOrder.Length - index;
        }
        int selected = neighbors.Length == 1 ? neighbors[0] : neighbors.OrderByDescending(id =>
            50L * (counts.GetValueOrDefault(id) + 250L * (2 * Math.Max(0, 5 - Relation(id, owner.Id) / 20) + (Player(id) ? 1 : 0))) +
            Math.Max(0, 50 - Rank(id))).First();
        return Classify(selected) <= 1 ? new(corps.Id, selected) : none;
    }
}
