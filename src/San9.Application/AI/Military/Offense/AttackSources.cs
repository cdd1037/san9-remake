using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Planning;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackSources(CorpsForces forces, MilitaryOrders orders, BattlefieldAssessment battlefield,
    FormationPlanner formations, DefenseAssignments defenses)
{
    // Before an urgent trade only check the launch site. Do not plan routes,
    // consume orders or reserve every potential deputy for a speculative march.
    internal IReadOnlySet<int> TradeReserve(AiState state, AiCorpsState strategy, WorkWindow attack, bool fulfill)
    {
        var reserved = new HashSet<int>();
        if (attack.Open)
            foreach (var campaign in state.Campaigns)
            {
                if (campaign.CorpsId != forces.CorpsId || campaign.Pending.IsEmpty) continue;
                foreach (var part in campaign.Pending)
                    if (part.DepartureDay < forces.World.Clock.DayNumber + ReinforcementWindow)
                        reserved.UnionWith(part.OfficerIds);
            }
        var request = fulfill && forces.AttackRequest is { } promise &&
            forces.GetSettlement(promise.TargetSettlementId) is { } site && site.OwnerId == promise.TargetForceId &&
            forces.Target(site) ? site : null;
        if (!attack.CanStart && request is null) return reserved;
        var commitments = new CampaignCommitments(state.Campaigns, forces.CorpsId);
        foreach (var home in forces.WorkSources)
        {
            if (home.Kind != SettlementKind.City || !home.MerchantPresent || home.FoodTradeUsed ||
                forces.People(home.Id).Length < 2) continue;
            var post = battlefield.Holdings.Homes[home.Id];
            OfficerState[]? Crew(SettlementState target, bool forRequest) => orders.AbandonedTargets.Contains(target.Id)
                ? null : Ready(home, forRequest, post.ThreatId == target.Id ? null : post,
                    commitments.Available(home) - post.Hold(target.Id), commitments);
            var crew = attack.CanStart && home.Morale >= AttackMorale
                ? forces.Objectives(home, strategy.TargetSettlementId).Select(t => Crew(t, false)).FirstOrDefault(c => c is not null)
                : null;
            if (crew is null && request is not null) crew = Crew(request, true);
            if (crew is null) continue;
            reserved.Add(crew[0].Id);
            reserved.Add(crew.Skip(1).MinBy(p => forces.Ability(p).Politics)!.Id);
        }
        return reserved;
    }

    internal AttackOrigin? ForRequest(SettlementState place, int target, AttackCandidate? trace)
    {
        defenses.ReviewDefense();
        var post = battlefield.Holdings.Homes[place.Id];
        long available = orders.Commitments.Available(place);
        long hold = post.Hold(target);
        trace?.HomeThreat = post.Threat;
        trace?.Hold = hold;
        return Select(place, true, post.ThreatId == target ? null : post, available - hold, trace);
    }

    internal AttackOrigin? ForCampaign(SettlementState place)
    {
        var post = battlefield.Holdings.Homes[place.Id];
        long available = place.Soldiers - post.Reserve;
        var ready = Select(place, false, null, available);
        return ready is null || post.CommanderId is null ? ready :
            ready with { Spare = Select(place, false, post, available) };
    }

    private OfficerState[]? Ready(SettlementState place, bool request, Post? guard, long available,
        CampaignCommitments commitments)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? RequestMorale : AttackMorale) || available < minimum ||
            forces.People(place.Id).Length < 2) return null;
        var commanders = defenses.AvailableCommanders(place.Id, guard);
        if (commitments.HasOfficers) commanders = commanders.Where(commitments.Free).ToArray();
        if (commanders.Length < 2 || forces.Capacity(commanders[0]) < minimum) return null;
        return commanders;
    }

    private AttackOrigin? Select(SettlementState place, bool request, Post? guard, long available,
        AttackCandidate? trace = null)
    {
        if (Ready(place, request, guard, available, request ? orders.Commitments : default) is not { } commanders)
            return null;
        long money = forces.OffensiveFunds;
        trace?.Funds = money;
        if (formations.Survey(commanders, money) is not { } pair)
        {
            trace?.Assessment = AttackAssessment.NoAffordableFormation;
            return null;
        }
        var strength = formations.CommandStrength(place, commanders, pair, request ? 1 : orders.Remaining, money, available);
        available = Math.Min(strength.Commandable, available);
        long potential = Math.Min(strength.First, available);
        return potential < MinimumAttack(place) ? null : new(place, commanders, available, pair, potential);
    }
}
