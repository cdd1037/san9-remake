using System.Collections.Immutable;
using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultPlanner(CorpsForces forces, MilitaryOrders orders,
    AssaultEstimate estimates, MarchApproach approaches, ConstructionPlanner construction, WavePlanner waves)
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
        int arrival = sources.Min(s => s.Days);
        var need = estimates.Assess(target, policy, arrival);
        if (need.TooLate(arrival, directed) || available < need.Advantage) return null;
        var (demand, relief) = estimates.OpeningDemand(target, sources, policy, need);
        if (need.Support.Own > 0 && need.Support.Own >= need.Defense && demand <= 0) return null;
        var columns = estimates.Allocate(target, sources, demand, need.Minimum);
        long delivered = columns.Sum(c => (long)c.Soldiers);
        // A reachable city can establish a forward post when the campaign lacks
        // depth or the opening cannot fight. Commit to that choice before ranking.
        if (need.Support.Total == 0 && (available < demand || delivered < need.Minimum) &&
            sources.Any(s => s.Origin == lead) && PrepareBase(target, lead, sources, policy, directed, regions, group) is { } post)
            return post;
        if (columns.Count == 0) return null;
        int contact = columns.Min(c => c.Source.Days);
        if (contact != arrival) need = estimates.Assess(target, policy, contact);
        return need.Satisfied(available, delivered, contact, directed)
            ? new(target, lead, sources, policy, directed, need, available, columns, relief) : null;
    }

    private Assault? PrepareBase(SettlementState target, AttackOrigin lead, List<AttackSource> sources,
        AssaultPolicy policy, bool directed, ImmutableArray<int> regions, AiGroup group)
    {
        if (construction.Plan(lead, group, target, regions) is not { } build) return null;
        long available = sources.Count == 0 ? lead.Available : sources.Sum(s => s.Origin.Available);
        var need = estimates.Assess(target, policy, build.Days);
        return available < need.Advantage || need.TooLate(build.Days, directed) ? null :
            new(target, lead, sources, policy, directed, need, available, [], 0, build);
    }

    internal bool ExecuteAssault(Assault assault, Reserves? reserves = null) =>
        orders.More && (assault.Build is { } build
            ? orders.Send(build.Command) : waves.LaunchWave(assault, reserves));
}
