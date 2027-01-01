using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class GovernanceMaintenance
{
    internal static void DissolveForced(WorldMutation world, int corpsId, string reason, List<DomainEvent> events)
    {
        var corps = world.Corps[corpsId];
        if (corps.IsRoot) throw new ArgumentException("Cannot dissolve the root corps.");
        int root = ResourceAccounts.Root(world, corps.OwnerId).Id;
        foreach (var resource in new[] { ResourceKind.Money, ResourceKind.Food })
        {
            long amount = ResourceAccounts.Balance(world, new(ResourceOwnerKind.Corps, corps.Id), resource);
            ResourceAccounts.Change(world, new(ResourceOwnerKind.Corps, corps.Id), resource, -amount, $"{reason}-corps-dissolved", null, events);
            ResourceAccounts.Change(world, ResourceAccounts.Resolve(world, corps.OwnerId, null), resource, amount, $"{reason}-corps-dissolved", null, events);
        }
        MergeIntoRoot(world, corps, root, events);
    }

    internal static void MergeIntoRoot(WorldMutation world, CorpsState corps, int root, List<DomainEvent> events)
    {
        foreach (var s in world.Settlements.Values.Where(s => s.CorpsId == corps.Id).ToArray()) world.Replace(s with { CorpsId = root });
        foreach (var u in world.Units.Values.Where(u => u.CorpsId == corps.Id).ToArray()) world.Replace(u with { CorpsId = root });
        RedirectReturns(world, corps.Id, root);
        world.RemoveCorps(corps.Id);
        ReleaseGovernor(world, corps.LeaderId);
        events.Add(new CorpsDissolvedEvent(world.Clock, corps.OwnerId, corps.Id, root));
    }

    private static void ReleaseGovernor(WorldMutation world, int? officerId)
    {
        if (officerId is int id && world.Officers.TryGetValue(id, out var previous) &&
            previous.Status == OfficerStatus.Governor && !world.Corps.Values.Any(c => c.LeaderId == id))
            world.Replace(previous with { Status = OfficerStatus.Serving });
    }

    internal static void AppointGovernor(WorldMutation world, ForceState force, int? previous, OfficerState leader)
    {
        if (previous != leader.Id) ReleaseGovernor(world, previous);
        if (force.AdviserId == leader.Id) world.Replace(force with { AdviserId = null });
        world.Replace(leader with { Status = OfficerStatus.Governor });
    }

    private static void RedirectReturns(WorldMutation world, int source, int? destination) =>
        world.SetSimulation(world.Simulation with { Tasks = world.Simulation.Tasks.Select(t =>
            t.Journey?.ReturnLeg is { } leg && leg.CorpsId == source
                ? t with { Journey = t.Journey with { ReturnLeg = leg with { CorpsId = destination } } } : t).ToImmutableArray() });

    internal static bool EligibleMember(WorldMutation world, CorpsState corps, OfficerState person) =>
        person.IsServing && (corps.IsRoot || person.Status != OfficerStatus.Ruler && person.Id != world.Forces[corps.OwnerId].LeaderId);

    internal static OfficerState[] Members(WorldMutation world, CorpsState corps) => world.OwnedOfficers(corps.OwnerId)
        .Where(p => EligibleMember(world, corps, p) && corps.Includes(PersonnelLocations.Corps(world, p))).ToArray();

    internal static bool CanSurvive(WorldMutation world, CorpsState corps, IEnumerable<OfficerState> members) =>
        members.Any() && world.Settlements.Values.Any(s => s.OwnerId == corps.OwnerId && corps.Includes(s.CorpsId) && s.Kind == SettlementKind.City &&
            (!corps.IsRoot || !s.IsDestroyed));

    internal static bool CanMerge(CorpsState root, CorpsState child) =>
        (ulong)root.Treasury.Money + child.Treasury.Money <= uint.MaxValue &&
        (ulong)root.Treasury.Food + child.Treasury.Food <= uint.MaxValue;

    internal static bool CanLose(WorldMutation world, int? assignment, Func<OfficerState, bool> leaving, int? lostPlace = null)
    {
        if (assignment is not int id || !world.Corps.TryGetValue(id, out var corps) || corps.IsRoot) return true;
        return CanMerge(ResourceAccounts.Root(world, corps.OwnerId), corps) ||
            Members(world, corps).Any(p => !leaving(p)) &&
            world.Settlements.Values.Any(s => s.Id != lostPlace && s.CorpsId == id && s.Kind == SettlementKind.City);
    }

    internal static CommandRejection RepairCorps(WorldMutation world, int corpsId, GovernanceRulebook rules, List<DomainEvent> events)
    {
        if (!world.Corps.TryGetValue(corpsId, out var corps) || corps.IsRoot) return CommandRejection.None;
        var people = Members(world, corps);
        if (!CanSurvive(world, corps, people))
            return CorpsGovernance.Dissolve(world, corps, events);
        if (people.Any(p => p.Id == corps.LeaderId)) return CommandRejection.None;
        var leader = rules.SelectSuccessor(people, corps.LeaderId!.Value, world.AbilitiesFor(people))!;
        world.Replace(corps with { LeaderId = leader.Id });
        AppointGovernor(world, world.Forces[corps.OwnerId], corps.LeaderId, leader);
        events.Add(new CorpsLeaderChangedEvent(world.Clock, world.Corps[corps.Id], corps.LeaderId!.Value)
        { Occurrence = PersonOccurrence.Capture(world, leader) });
        return CommandRejection.None;
    }
}

public sealed record CommanderChangedEvent(GameClock Clock, int PlaceId, int? OfficerId) : DomainEvent
{
    [System.Text.Json.Serialization.JsonRequired] public int? PreviousId { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public int? ForceId { get; init; }
}
public sealed record CorpsLeaderChangedEvent(GameClock Clock, CorpsState Result, int PreviousId) : CorpsAppointmentEvent(Clock, Result)
{
    [System.Text.Json.Serialization.JsonRequired] public PersonOccurrence Occurrence { get; init; } = null!;
}
