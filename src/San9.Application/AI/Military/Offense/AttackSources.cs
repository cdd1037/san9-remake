using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AttackSources(CorpsForces forces, MilitaryOrders orders, BattlefieldAssessment battlefield,
    FormationPlanner formations, DefenseAssignments defenses)
{
    internal AttackOrigin? ForRequest(SettlementState place, int target) =>
        Select(place, true, defenses.GuardAt(place, target));

    internal AttackOrigin? ForCampaign(SettlementState place, Post? guard = null) => Select(place, false, guard);

    private AttackOrigin? Select(SettlementState place, bool request, Post? guard)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? 70 : AttackMorale) || place.Soldiers < (request ? 10000 : minimum) ||
            forces.People(place.Id).Length < 2) return null;
        long reserve = Math.Max(battlefield.Reserve(place), guard?.Guard ?? 0);
        if (place.Soldiers - reserve < minimum) return null;
        var commanders = defenses.AvailableCommanders(place.Id, guard);
        if (commanders.Length < 2 || forces.Capacity(commanders[0]) < minimum) return null;
        var formation = guard?.CommanderId is null ? formations.AttackFormation(place.Id) : formations.Basic([commanders[0]]);
        if (formation is not { } pair) return null;
        var strength = formations.CommandStrength(place, commanders, pair, request ? 1 : orders.Remaining,
            request ? forces.Corps.Treasury.Money : forces.OffensiveFunds);
        long potential = Math.Min(strength.First, place.Soldiers - reserve);
        return potential < minimum ? null : new(place, commanders, reserve, pair, potential);
    }
}
