using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackSources(CorpsForces forces, MilitaryOrders orders, BattlefieldAssessment battlefield,
    FormationPlanner formations, DefenseAssignments defenses)
{
    internal AttackOrigin? ForRequest(SettlementState place, int target)
    {
        defenses.ReviewDefense();
        var post = battlefield.Holdings.Homes[place.Id];
        return Select(place, true, post.ThreatId == target ? null : post, post.Hold(target));
    }

    internal AttackOrigin? ForCampaign(SettlementState place)
    {
        var post = battlefield.Holdings.Homes[place.Id];
        var ready = Select(place, false, null, post.Reserve);
        return ready is null || post.CommanderId is null ? ready :
            ready with { Spare = Select(place, false, post, post.Reserve) };
    }

    private AttackOrigin? Select(SettlementState place, bool request, Post? guard, long reserve)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? 70 : AttackMorale) || place.Soldiers - reserve < minimum ||
            forces.People(place.Id).Length < 2) return null;
        var commanders = defenses.AvailableCommanders(place.Id, guard);
        if (commanders.Length < 2 || forces.Capacity(commanders[0]) < minimum) return null;
        var formation = guard?.CommanderId is null ? formations.AttackFormation(place.Id) : formations.Basic([commanders[0]]);
        if (formation is not { } pair) return null;
        var strength = formations.CommandStrength(place, commanders, pair, request ? 1 : orders.Remaining,
            request ? forces.Corps.Treasury.Money : forces.OffensiveFunds, place.Soldiers - reserve);
        long available = Math.Min(strength.Commandable, place.Soldiers - reserve);
        long potential = Math.Min(strength.First, available);
        return potential < minimum ? null : new(place, commanders, available, pair, potential);
    }
}
