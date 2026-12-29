using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultEstimate(CorpsForces forces, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, GarrisonIntel garrisons, SiegeAssessment sieges)
{
    internal TargetForecast Forecast(SettlementState target, int arrival, bool opening = false, MarchRisk? risk = null)
    {
        int deadline = arrival + ReinforcementWindow;
        long defense = battlefield.Defense(target, deadline);
        var support = Committed(target, deadline, arrival);
        // A defender able to reinforce before contact changes the odds of the
        // opening itself. Later waves see the actual battle and known arrivals.
        long relief = opening && support.Total == 0 && !forces.Force.IsBarbarian && target.Soldiers > 0 && CanReceive(target)
            ? PotentialRelief(target, arrival, risk) : 0;
        var contest = forces.Force.IsBarbarian ? default : sieges.Contest(target);
        return new(defense, relief, support, contest, contest.LossBefore(arrival, target.Soldiers));
    }

    // A single attack can keep the promise even if the column cannot survive
    // until a later reinforcement window. Allies cannot discharge it for us.
    internal bool CanFulfill(SettlementState target, long expiry, AttackRequestReview? trace)
    {
        bool covered = false;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || unit.Order?.SettlementId != target.Id &&
                unit.EffectiveOrder?.SettlementId != target.Id) continue;
            if (battlefield.AssaultOrder(unit, target) is not { } order)
            {
                trace?.Observe(new(unit.Id, null, null, StrikeAssessment.Unavailable));
                continue;
            }
            if (navigation.DirectAssaultDays(unit, order) is not int arrival)
            {
                trace?.Observe(new(unit.Id, null, null, StrikeAssessment.Blocked));
                continue;
            }
            var exchange = sieges.Assault(target, unit, arrival);
            var assessment = exchange.Fire is not int fire || fire >= expiry ? StrikeAssessment.TooLate :
                fire > exchange.LastDay ? StrikeAssessment.LostBeforeContact : StrikeAssessment.Timely;
            trace?.Observe(new(unit.Id, exchange.Fire, exchange.LastDay, assessment));
            covered |= assessment == StrikeAssessment.Timely;
        }
        return covered;
    }

    private AttackSupport Committed(SettlementState target, int days, int contact)
    {
        long total = 0;
        var mix = new AssaultMix();
        int? last = null;
        foreach (var unit in forces.World.Units)
        {
            if (battlefield.AssaultOrder(unit, target) is not { } order) continue;
            if (navigation.OrderDays(unit, order, days) is not int arrival || arrival > days) continue;
            int until = sieges.Assault(target, unit, arrival).LastDay;
            if (until < Math.Max(arrival, contact)) continue;
            last = Math.Min(last ?? int.MaxValue, until);
            if (unit.OwnerId == forces.Owner)
            {
                // Wounds indicate pressure, not an observed daily rate. Never discount marching units.
                bool engaged = unit.ContactTarget is { IsSettlement: true } hit && hit.Id == target.Id;
                long risk = target.Soldiers > 0 && engaged
                    ? Math.Min(unit.Soldiers / 2, unit.Soldiers / 5L + unit.Wounded) : 0;
                mix = mix.Add(forces.IsSiege(navigation.AssaultFormation(unit, target.Id).Id), unit.Soldiers, risk);
            }
            total += unit.Soldiers;
        }
        return new(mix, total, last);
    }

    internal (int Arrival, int Deadline)? Rendezvous(SettlementState target, ImmutableArray<int> rally)
    {
        int arrival = int.MaxValue, escort = int.MaxValue, deadline = int.MaxValue;
        foreach (int id in rally)
        {
            if (forces.GetUnit(id) is not { } unit || !forces.Direct(unit) ||
                battlefield.AssaultOrder(unit, target) is not { } attack ||
                navigation.OrderDays(unit, attack) is not int days) continue;
            int until = sieges.Assault(target, unit, days).LastDay;
            if (until < days) continue;
            // An early escort must not advance the next main column on every review.
            if (unit.Policies == EscortPolicies) escort = Math.Min(escort, days);
            else arrival = Math.Min(arrival, days);
            deadline = Math.Min(deadline, until);
        }
        if (arrival == int.MaxValue) arrival = escort;
        return arrival == int.MaxValue ? null : (arrival, deadline);
    }

    // Estimate one nearby response, not the defender's future turn. No access to its
    // tasks or next orders. Limit relief by the receiving space and the available troops.
    private long PotentialRelief(SettlementState target, int approach, MarchRisk? approachRisk)
    {
        int window = Math.Min(ResponseDays, approach - ReinforcementWindow);
        if (window <= 0 || target.OwnerId is not int owner ||
            target.ConfusionDaysRemaining > 0 || forces.March is not { } march) return 0;
        var force = forces.World.Forces.First(f => f.Id == owner);
        if (!forces.CanReinforce(target, force) || !forces.CanSelect(force, march)) return 0;
        long space = battlefield.FreeCapacity(target);
        if (space < MinimumRoutineLoad) return 0;
        uint capacity = forces.FormationCapacity(march);
        if (capacity == 0) return 0;
        var travel = forces.Rules.Travel(march.Land, march.Naval, capacity);
        var destination = forces.Rules.SettlementArea(target);
        int deadline = Math.Min(ResponseDays, window + ReinforcementWindow / 2);
        long best = 0;
        long Relief(long amount, int days) => days <= window ? amount * 2 / 3 : amount / 2;
        foreach (var source in forces.World.Settlements)
        {
            if (source.Id == target.Id || source.OwnerId != owner || source.Soldiers <= 1000 ||
                !CanReceive(source) || source.ConfusionDaysRemaining > 0 || !forces.Rules.TryPlace(source, out _)) continue;
            // A forecast sortie on the approach cannot also reinforce the destination.
            if (approachRisk?.Sites.TryGetValue(source.Id, out var exposure) == true && exposure.Sortie > 0) continue;
            long reserve = battlefield.StandingGuard(source);
            if (source.Soldiers <= reserve) continue;
            int days = travel.OptimisticDays(forces.Rules.SettlementArea(source), destination);
            if (days > deadline || Relief(Math.Min(space, source.Soldiers - reserve), days) <= best)
                continue;
            // Project no future invasions. Use current commitments against the donor.
            long pressure = 0;
            foreach (var unit in forces.World.Units)
                if (unit.OwnerId != owner && CanContribute(unit) && unit.EffectiveOrder is
                    { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == source.Id)
                    pressure += unit.Soldiers;
            long usable = Math.Min(space, source.Soldiers - Math.Max(reserve, pressure));
            if (usable <= 0) continue;
            long command = 0;
            uint largest = 0;
            foreach (var officer in garrisons.Residents(source))
            {
                uint column = Math.Min(capacity, CommanderCapacity.Read(force, officer, forces.Governance));
                largest = Math.Max(largest, column);
                command += column;
                if (largest >= usable || largest == capacity && command >= usable) break;
            }
            long amount = Math.Min(usable, command);
            if (amount < MinimumRoutineLoad || Relief(amount, days) <= best ||
                navigation.OpenRoadDays(owner, source, target,
                    forces.Rules.Travel(march.Land, march.Naval, (uint)Math.Min(largest, amount)), deadline) is not int actual) continue;
            best = Math.Max(best, Relief(amount, actual));
        }
        return best;
    }

    internal (long Troops, int Days) HoldingThreat(SettlementState site, long threat)
    {
        if (!site.CanHostPersons) return (threat, 0);
        var geography = forces.Geography;
        bool decisive = site.Kind == SettlementKind.City && site.OwnerId is int enemy && geography.CityCount(enemy) == 1;
        int deadline = 0;
        foreach (var other in forces.Nearby(site))
        {
            if (other.Id == site.Id || decisive && other.OwnerId == site.OwnerId) continue;
            var response = battlefield.Counterattack(other, site, threat);
            if (response.Troops > threat) (threat, deadline) = response;
        }
        return (threat, deadline);
    }
}
