using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class RulerSuccession
{
    private static bool Eligible(OfficerState ruler, OfficerState person) =>
        person.Id != ruler.Id && person.IsServing && person.OwnerId == ruler.OwnerId;

    internal static bool IsCandidate(WorldMutation world, int rulerId, int candidateId) =>
        world.Officers.TryGetValue(candidateId, out var person) && Eligible(world.Officers[rulerId], person);

    internal static bool HasCandidate(WorldMutation world, OfficerState ruler) =>
        world.Officers.Values.Any(p => Eligible(ruler, p));

    internal static ImmutableArray<int> Candidates(WorldMutation world, int rulerId)
    {
        var ruler = world.Officers[rulerId];
        return world.Officers.Values.Where(p => Eligible(ruler, p)).Select(p => p.Id).Order().ToImmutableArray();
    }

    // Death cleanup can already have detached the ruler. Use the pre-removal snapshot.
    internal static OfficerState? Automatic(WorldMutation world, OfficerState previous) => world.Officers.Values
        .Where(p => Eligible(previous, p))
        .OrderByDescending(p => (p.ParentId == previous.Id || previous.ParentId == p.Id) && p.BirthYear > previous.BirthYear)
        .ThenByDescending(p => p.ParentId is not null && p.ParentId == previous.ParentId)
        .ThenByDescending(p => p.BloodlineId is not null && p.BloodlineId == previous.BloodlineId
            ? SuccessionAge(p.BirthYear, world.Clock.Year) : 0)
        .ThenByDescending(p => p.SuccessionPriority)
        .ThenByDescending(p => Sum(world.Abilities(p)))
        .ThenBy(p => p.Id).FirstOrDefault();

    // Keep the legacy ranking of unknown births in existing scenarios.
    private static long SuccessionAge(int birthYear, int year) => birthYear == 0
        ? Math.Max(1, (long)year + 1) : GameYear.InclusiveYears(birthYear, year);

    private static long Sum(OfficerAbilities abilities) => (long)abilities.War + abilities.Intelligence + abilities.Politics + abilities.Leadership;

    internal static void Commit(WorldMutation world, int forceId, int previousId, int successorId, List<DomainEvent> events)
    {
        Appoint(world, forceId, previousId, successorId, events);
        var successor = world.Officers[successorId];
        foreach (var person in world.Officers.Values.Where(p => p.OwnerId == forceId && p.Id != successorId).OrderBy(p => p.Id).ToArray())
            RecruitmentRules.SetLoyalty(world, person.Id, forceId,
                Math.Max(0, person.LoyaltyTo(forceId) - PersonnelRulebook.AffinityDistance(person, successor) / 2), "ruler-succession", events);
    }

    // Leadership and administrative succession are shared; historical events can own a different loyalty policy.
    internal static void Appoint(WorldMutation world, int forceId, int? previousId, int successorId, List<DomainEvent> events)
    {
        var successor = world.Officers[successorId];
        if (!successor.IsServing || successor.OwnerId != forceId || successorId == previousId)
            throw new InvalidOperationException("Invalid ruler successor.");
        var root = ResourceAccounts.Root(world, forceId);
        int corpsId = PersonnelLocations.Corps(world, successor) ?? root.Id;
        var force = world.Forces[forceId];
        world.Replace(force with { LeaderId = successorId, AdviserId = force.AdviserId == successorId ? null : force.AdviserId });
        world.Replace(successor with { Status = OfficerStatus.Ruler, OfficeId = null, StatusStartYear = world.Clock.Year });
        if (corpsId != root.Id) GovernanceMaintenance.DissolveForced(world, corpsId, "ruler-succession", events);
        world.Replace(world.Corps[root.Id] with { LeaderId = successorId, Delegation = new GeneralDelegation() });
        events.Add(new ForceLeaderChangedEvent(world.Clock, forceId, previousId, successorId));
    }
}
