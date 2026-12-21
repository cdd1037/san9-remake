using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultPlanner(CorpsForces forces,
    AssaultEstimate estimates, MarchApproach approaches)
{
    internal Assault? Review(SettlementState target, AttackOrigin[] origins, AiGroup group, bool directed,
        AttackOrigin? bypassFrom = null, SettlementState? intervening = null)
    {
        var candidates = forces.Force.IsBarbarian ? origins.Where(o => forces.CanStage(o.Place, target, directed)).ToArray() : origins;
        var policy = estimates.PolicyFor(target, group);
        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
            if (approaches.Approach(candidate, target, candidate == bypassFrom ? intervening : null) is { } source) sources.Add(source);
        return Plan(target, directed, policy, sources);
    }

    internal Assault? Plan(SettlementState target, bool directed, AssaultPolicy policy,
        List<AttackSource> sources)
    {
        if (sources.Count == 0) return null;
        long available = sources.Sum(s => s.Origin.Available);
        var first = sources.MinBy(s => s.Days)!;
        int arrival = first.Days;
        var need = estimates.Assess(target, policy, arrival, opening: true, first.Risk);
        if (need.TooLate(arrival, directed) || available < need.Advantage) return null;
        var demand = estimates.OpeningDemand(target, first, policy, need, forces.OffensiveFunds);
        if (need.Support.Own > 0 && need.Support.Own >= need.Defense && demand <= 0) return null;
        var timing = AssaultTiming.For(target, need.Support.LastDay, forces.Force.IsBarbarian);
        var columns = estimates.Allocate(target, sources, demand, need.Minimum, timing);
        if (columns.Count == 0) return null;
        var forecast = WaveForecast.Preview(columns, timing);
        int contact = forecast.Contact;
        if (forecast.FirstRisk != first.Risk || contact != arrival)
        {
            var later = estimates.Assess(target, policy, contact, opening: true, forecast.FirstRisk);
            if (timing == AssaultTiming.Coordinated && arrival < contact)
            {
                long early = 0;
                foreach (var column in columns)
                    if (column.Source.Days == arrival && column.Source.Risk is null) early += column.Soldiers;
                if (need.PreferEarly(target, arrival, early, later, contact, directed))
                {
                    columns.RemoveAll(c => c.Source.Days != arrival || c.Source.Risk is not null);
                    return new(target, sources, policy, directed, need, columns, timing, WaveForecast.Preview(columns, timing));
                }
            }
            need = later;
        }
        return need.Satisfied(available, forecast.Soldiers, contact, directed)
            ? new(target, sources, policy, directed, need, columns, timing, forecast) : null;
    }
}
