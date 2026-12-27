using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.Diagnostics;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultPlanner(CorpsForces forces, OffensiveStrategy strategy, MilitaryOrders orders,
    BattlefieldAssessment battlefield, GarrisonIntel garrisons, AssaultEstimate estimates, MarchApproach approaches,
    FormationPlanner formations)
{
    internal bool MayAdvance(SettlementState target, AttackOrigin[] origins, bool directed)
    {
        var policy = strategy.PolicyFor(target);
        long first = policy.MinimumWave(target.Soldiers), depth = policy.Advantage(target.Soldiers);
        foreach (var origin in origins)
        {
            if (!forces.CanStage(origin.Place, target, directed)) continue;
            first -= origin.Potential;
            depth -= origin.Available;
            if (first <= 0 && depth <= 0) return true;
        }
        // Only real partners can change the minimum wave. A rival may reduce
        // the advantage required, so time its assault only if that could matter.
        return first <= 0 && battlefield.Pressure(target.Id).Length > 0 ||
            forces.World.Units.Any(u => battlefield.AssaultOrder(u, target) is not null);
    }

    internal Assault? Review(SettlementState target, AttackOrigin[] origins, bool directed,
        AttackOrigin? bypassFrom = null, SettlementState? intervening = null)
    {
        var candidates = forces.Force.IsBarbarian ? origins.Where(o => forces.CanStage(o.Place, target, directed)).ToArray() : origins;
        var policy = strategy.PolicyFor(target);
        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
            if (approaches.Approach(candidate, target, candidate == bypassFrom ? intervening : null) is { } source) sources.Add(source);
        return Plan(target, directed, policy, sources);
    }

    internal Assault? Plan(SettlementState target, bool directed, AssaultPolicy policy,
        List<AttackSource> sources)
    {
        var trace = forces.Diagnostics?.Consider(forces, target);
        if (sources.Count == 0) return Skip(AttackAssessment.NoApproach);
        long available = sources.Sum(s => s.Origin.Available);
        trace?.Available = available;
        var first = sources.MinBy(s => s.Days)!;
        int arrival = first.Days;
        var initial = estimates.Forecast(target, arrival, opening: true, first.Risk);
        var need = initial.Requirements(policy);
        trace?.Forecast = AttackForecast.From(arrival, initial, need, policy);
        if (need.TooLate(arrival, directed)) return Skip(AttackAssessment.TooLate);
        if (available < need.Advantage) return Skip(AttackAssessment.InsufficientDepth);
        long money = forces.OffensiveFunds;
        var demand = OpeningDemand(target, first, policy, need, money);
        trace?.RecordDemand(money, demand, Math.Max(demand, need.Minimum));
        if (need.Support.Own > 0 && need.Support.Own >= need.Defense && demand <= 0) return Skip(AttackAssessment.DemandMet);
        var timing = AssaultTiming.For(target, need.Support.LastDay, forces.Force.IsBarbarian);
        var columns = Allocate(target, sources, demand, need.Minimum, timing);
        if (columns.Count == 0) return Skip(AttackAssessment.NoColumn);
        var forecast = WaveForecast.Preview(columns, timing);
        int contact = forecast.Contact;
        if (forecast.FirstRisk != first.Risk || contact != arrival)
        {
            var later = estimates.Forecast(target, contact, opening: true, forecast.FirstRisk).Requirements(policy);
            if (timing == AssaultTiming.Coordinated && arrival < contact)
            {
                long early = 0;
                foreach (var column in columns)
                    if (column.Source.Days == arrival && column.Source.Risk is null) early += column.Soldiers;
                if (need.PreferEarly(target, arrival, early, later, contact, directed))
                {
                    columns.RemoveAll(c => c.Source.Days != arrival || c.Source.Risk is not null);
                    forecast = WaveForecast.Preview(columns, timing);
                    return Propose();
                }
            }
            need = later;
        }
        return need.Satisfied(available, forecast.Soldiers, contact, directed)
            ? Propose() : Skip(AttackAssessment.InsufficientWave);

        Assault? Skip(AttackAssessment reason)
        {
            trace?.Assessment = reason;
            return null;
        }

        Assault Propose()
        {
            trace?.Planned = forecast.Soldiers;
            trace?.MarchDays = forecast.Contact;
            trace?.Assessment = AttackAssessment.Proposed;
            return new(target, sources, policy, directed, need, columns, timing, forecast);
        }
    }

    // Price even the first column against the remaining mission. An exposed
    // route needs the full strength used to assess its risk.
    internal uint ColumnSize(AttackSource source, long demand, int teams = 0, long assigned = 0)
    {
        var origin = source.Origin;
        if (teams >= origin.Officers.Length - 1) return 0;
        long available = Math.Min(origin.Potential - assigned, forces.Capacity(origin.Officers[teams]));
        long minimum = MinimumAttack(origin.Place);
        if (!forces.Force.IsBarbarian)
        {
            available = Math.Min(available, forces.FormationCapacity(origin.Formations));
            if (source.Risk is null)
                available = Math.Min(available, Math.Max(1, (demand + minimum - 1) / minimum) * minimum);
        }
        return available >= minimum ? (uint)available : 0;
    }

    // Each allocation consumes a commander and an order. Re-rank the next available
    // commander at each origin until demand is covered or no team can leave.
    internal List<Allocation> Allocate(SettlementState target, List<AttackSource> sources, long demand, long required,
        AssaultTiming? timing = null)
    {
        var output = new List<Allocation>();
        var used = new Dictionary<AttackSource, (long Soldiers, int Teams)>();
        int slots = AttackSlots(forces.Force, orders.Remaining);
        int latest = 0;
        long taken = 0;
        long desired = Math.Max(required, demand);
        while (output.Count < slots && (output.Count == 0 || taken < desired))
        {
            AttackSource? best = null;
            long score = -1;
            uint amount = 0;
            foreach (var source in sources)
            {
                var origin = source.Origin;
                var (assigned, teams) = used.GetValueOrDefault(source);
                uint available = ColumnSize(source, desired - taken, teams, assigned);
                if (available == 0) continue;
                long value = source.Value(available);
                // Prefer a second direction among comparable, synchronized columns.
                // The preference affects selection only, never combat strength.
                if (timing is { } schedule && !forces.Force.IsBarbarian && output.Count > 0 && teams == 0 &&
                    target.Soldiers > 0 &&
                    schedule.Miss(Math.Min(output[0].Source.Days, source.Days), Math.Max(latest, source.Days)) == 0 &&
                    OppositeSides(forces.Rules.Place(output[0].Source.Origin.Place).Position, forces.Rules.Place(origin.Place).Position,
                        forces.Rules.Place(target).Position))
                    value += Math.Min(value / 4, target.Soldiers / 10);
                if (value <= score) continue;
                best = source;
                score = value;
                amount = available;
            }
            if (best is null) break;
            output.Add(new(best, amount));
            latest = Math.Max(latest, best.Days);
            var prior = used.GetValueOrDefault(best);
            used[best] = (prior.Soldiers + amount, prior.Teams + 1);
            taken += amount;
        }
        return output;
    }

    internal long OpeningDemand(SettlementState target, AttackSource first,
        AssaultPolicy policy, AssaultNeed need, long money)
    {
        long relief = need.Defense - target.Soldiers;
        int percent = target.Soldiers == 0 ? 200 : policy.DemandPercent;
        long garrison = target.Soldiers;
        if (garrison > 0 && need.Support.Total == 0 && policy.Leader is { } leader)
        {
            var origin = first.Origin;
            uint troops = ColumnSize(first, need.Defense * percent / 100);
            var (siege, power) = formations.PreviewOpening(origin.Place, origin.Officers,
                target, first.Survey, money, troops, relief);
            garrison = power.GarrisonDemand(target.Soldiers);
            percent += AssessAssault(leader, target, first, siege);
        }
        // The same neighboring troops may defend the site or retake it. Cover the larger threat once.
        long demand = (garrison + relief) * percent / 100;
        return estimates.HoldingThreat(target, demand).Troops - need.Support.Own;
    }

    private int AssessAssault(OfficerState leader, SettlementState target, AttackSource main, bool siege)
    {
        // Use the earliest projected column and the strongest resident defender.
        // Only an already viable opening wave needs this estimate.
        int attack = forces.Ability(main.Origin.Officers[0]).Leadership;
        int defense = garrisons.ResidentLeadership(target);

        int adjustment = Math.Clamp((defense - attack) / 3, -10, 10);
        adjustment += Math.Min(10, main.Days / ReinforcementWindow * 2);
        adjustment += !forces.Fortified(target) || siege ? -5 : 5;

        // A less experienced decision maker stays closer to the temperament baseline.
        var ability = forces.Ability(leader);
        int judgment = (int)Math.Min(100, ((long)ability.Leadership + ability.Intelligence) / 2);
        return Math.Clamp(adjustment, -15, 15) * judgment / 100;
    }

    private static long ScreenDeadline(List<AssaultColumn> plans, int site)
    {
        long deadline = long.MaxValue;
        foreach (var column in plans)
            if (column.Risk?.Sites.TryGetValue(site, out var hit) == true)
                deadline = Math.Min(deadline, hit.First + column.Delay);
        return deadline == long.MaxValue ? 0 : deadline;
    }

    internal PinningTarget? SelectPinningTarget(SettlementState target, List<AssaultColumn> plans)
    {
        if (target.OwnerId is null) return null;
        Exposure? worst = null;
        foreach (var (_, credit, risk, _) in plans)
        {
            if (risk?.Strongest is not { } hit || hit.Guard < credit / 2 || hit.Guard <= (worst?.Guard ?? 0) ||
                hit.Battery.Site.OwnerId != target.OwnerId) continue;
            worst = hit;
        }
        if (worst is null) return null;
        var cover = worst.Battery.Site;
        long deadline = ScreenDeadline(plans, cover.Id);
        if (deadline <= 0 || orders.AbandonedTargets.Contains(cover.Id) || battlefield.HasAssault(cover, (int)deadline)) return null;
        long required = strategy.PolicyFor(cover).MinimumWave(battlefield.Defense(cover));
        return new(cover, deadline, required);
    }

    // A lone, unstaffed outpost can be taken by a single secondary commander.
    internal bool CanDetach(SettlementState target, Allocation column, AssaultNeed need, long relief) =>
        !forces.Force.IsBarbarian && target.CanHostPersons && !forces.Fortified(target) &&
        target.Facility?.BuilderUnitId is null && need.Contest.Total == 0 && need.Support.Total == 0 &&
        relief == 0 && column.Source.Risk is null && column.Soldiers == MinimumAttack(column.Source.Origin.Place) &&
        need.Defense * 2 < column.Soldiers && garrisons.Residents(target).Count == 0;
}
