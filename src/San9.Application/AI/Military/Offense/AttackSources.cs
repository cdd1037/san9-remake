using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackSources(CorpsForces forces, MilitaryOrders orders, BattlefieldAssessment battlefield,
    FormationPlanner formations, DefenseAssignments defenses)
{
    internal AttackOrigin? ForRequest(SettlementState place, int target, AttackCandidate? trace)
    {
        defenses.ReviewDefense();
        var post = battlefield.Holdings.Homes[place.Id];
        long available = orders.Commitments.Available(place);
        long hold = post.Hold(target);
        trace?.HomeThreat = post.Threat;
        trace?.Hold = hold;
        return Select(place, true, post.ThreatId == target ? null : post, available - hold);
    }

    internal AttackOrigin? ForCampaign(SettlementState place)
    {
        var post = battlefield.Holdings.Homes[place.Id];
        long available = place.Soldiers - post.Reserve;
        var ready = Select(place, false, null, available);
        return ready is null || post.CommanderId is null ? ready :
            ready with { Spare = Select(place, false, post, available) };
    }

    private AttackOrigin? Select(SettlementState place, bool request, Post? guard, long available)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? 70 : AttackMorale) || available < minimum ||
            forces.People(place.Id).Length < 2) return null;
        var commanders = defenses.AvailableCommanders(place.Id, guard);
        if (request) commanders = commanders.Where(orders.Commitments.Free).ToArray();
        if (commanders.Length < 2 || forces.Capacity(commanders[0]) < minimum) return null;
        long money = request ? forces.Corps.Treasury.Money : forces.OffensiveFunds;
        if (formations.Survey(commanders, money) is not { } pair) return null;
        var strength = formations.CommandStrength(place, commanders, pair, request ? 1 : orders.Remaining, money, available);
        available = Math.Min(strength.Commandable, available);
        long potential = Math.Min(strength.First, available);
        return potential < minimum ? null : new(place, commanders, available, pair, potential);
    }
}
