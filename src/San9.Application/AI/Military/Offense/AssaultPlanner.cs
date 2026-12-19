using System.Collections.Immutable;
using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultPlanner(CorpsForces forces,
    AssaultEstimate estimates, MarchApproach approaches, ConstructionPlanner construction)
{
    internal Assault? Review(SettlementState target, AttackOrigin[] origins, AttackOrigin lead,
        ImmutableArray<int> regions, AiGroup group, bool directed, SettlementState? intervening = null)
    {
        var candidates = forces.Force.IsBarbarian ? origins.Where(o => forces.CanStage(o.Place, target, directed)).ToArray() : origins;
        var policy = estimates.PolicyFor(target, group);
        // A forward position on this side of a blocking fort needs no route through it.
        if (!candidates.Contains(lead) && PrepareBase(target, lead, [], policy, directed, regions, group) is { } post)
            return post;
        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
            if (approaches.Approach(candidate, target, candidate == lead ? intervening : null) is { } source) sources.Add(source);
        return Plan(target, lead, directed, policy, sources, regions, group);
    }

    internal Assault? Plan(SettlementState target, AttackOrigin lead, bool directed, AssaultPolicy policy,
        List<AttackSource> sources, ImmutableArray<int> regions = default, AiGroup group = AiGroup.Unassigned)
    {
        if (sources.Count == 0) return null;
        long available = sources.Sum(s => s.Origin.Available);
        var first = sources.MinBy(s => s.Days)!;
        int arrival = first.Days;
        var need = estimates.Assess(target, policy, arrival, opening: true, first.Risk);
        if (need.TooLate(arrival, directed) || available < need.Advantage) return null;
        var demand = estimates.OpeningDemand(target, first, policy, need);
        if (need.Support.Own > 0 && need.Support.Own >= need.Defense && demand <= 0) return null;
        var timing = AssaultTiming.For(target, need.Support.LastDay, forces.Force.IsBarbarian);
        var columns = estimates.Allocate(target, sources, demand, need.Minimum, timing);
        long delivered = columns.Sum(c => (long)c.Soldiers);
        // A reachable city can establish a forward post when the campaign lacks
        // depth or the opening cannot fight. Commit to that choice before ranking.
        if (need.Support.Total == 0 && (available < demand || delivered < need.Minimum) &&
            sources.Any(s => s.Origin == lead) && PrepareBase(target, lead, sources, policy, directed, regions, group) is { } post)
            return post;
        if (columns.Count == 0) return null;
        int end = columns.Max(c => c.Source.Days);
        var main = columns[0].Source;
        int contact = end;
        foreach (var column in columns)
        {
            int day = column.Source.Days + timing.Wait(column.Source.Days, end);
            if (day >= contact) continue;
            contact = day;
            main = column.Source;
        }
        if (main != first || contact != arrival)
        {
            var later = estimates.Assess(target, policy, contact, opening: true, main.Risk);
            if (timing == AssaultTiming.Coordinated && arrival < contact)
            {
                long early = 0;
                foreach (var column in columns)
                    if (column.Source.Days == arrival && column.Source.Risk is null) early += column.Soldiers;
                if (need.PreferEarly(target, arrival, early, later, contact, directed))
                {
                    columns.RemoveAll(c => c.Source.Days != arrival || c.Source.Risk is not null);
                    return new(target, lead, sources, policy, directed, need, columns, timing);
                }
            }
            need = later;
        }
        return need.Satisfied(available, delivered, contact, directed)
            ? new(target, lead, sources, policy, directed, need, columns, timing) : null;
    }

    private Assault? PrepareBase(SettlementState target, AttackOrigin lead, List<AttackSource> sources,
        AssaultPolicy policy, bool directed, ImmutableArray<int> regions, AiGroup group)
    {
        if (construction.Plan(lead, group, target, regions) is not { } build) return null;
        long available = sources.Count == 0 ? lead.Available : sources.Sum(s => s.Origin.Available);
        var need = estimates.Assess(target, policy, build.Days);
        return available < need.Advantage || need.TooLate(build.Days, directed) ? null :
            new(target, lead, sources, policy, directed, need, [], Build: build);
    }
}
