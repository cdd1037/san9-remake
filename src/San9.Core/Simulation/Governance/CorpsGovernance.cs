using San9.Core.Domain;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Simulation;

public sealed record DissolveCorpsCommand(Guid CommandId, int IssuerId, long Sequence, int CorpsId)
    : GameCommand(CommandId, IssuerId, Sequence);
public sealed record CorpsDissolvedEvent(GameClock Clock, int ForceId, int CorpsId, int DestinationCorpsId) : DomainEvent;
public sealed record CreateCorpsCommand(Guid CommandId, int IssuerId, long Sequence, ImmutableArray<int> CityIds, uint Money, uint Food, [property: JsonRequired] CorpsDelegation Delegation)
    : GameCommand(CommandId, IssuerId, Sequence)
{
    [JsonRequired] public int? GovernorId { get; init; }
}
public sealed record CorpsCreatedEvent(GameClock Clock, int ForceId, int CorpsId, int LeaderId, ImmutableArray<int> CityIds) : DomainEvent;
public sealed record ChangeCorpsCommand(Guid CommandId, int IssuerId, long Sequence, int CorpsId,
    ImmutableArray<int> CityIds, uint Money, uint Food, [property: JsonRequired] CorpsDelegation Delegation) : GameCommand(CommandId, IssuerId, Sequence);
public sealed record CorpsChangedEvent(GameClock Clock, int ForceId, int CorpsId, int LeaderId,
    ImmutableArray<int> CityIds) : DomainEvent;

internal static class CorpsGovernance
{
    internal static CommandRejection Change(WorldMutation world, ChangeCorpsCommand command, PersonnelRulebook geography,
        GovernanceRulebook rules, MilitaryRulebook? military, List<DomainEvent> events)
    {
        if (!world.Corps.TryGetValue(command.CorpsId, out var child) || child.OwnerId != command.IssuerId || child.IsRoot)
            return CommandRejection.InvalidCorps;
        return Organize(world, command.IssuerId, child, command.CityIds, null, new(command.Money, command.Food),
            command.Delegation, geography, rules, military, events);
    }

    internal static CommandRejection Create(WorldMutation world, CreateCorpsCommand command, PersonnelRulebook geography,
        GovernanceRulebook rules, MilitaryRulebook? military, List<DomainEvent> events)
    {
        if (world.Corps.Values.Count(c => c.OwnerId == command.IssuerId) >= GovernanceRulebook.MaximumCorpsPerForce ||
            world.AllCorps.ContainsKey(int.MaxValue)) return CommandRejection.InvalidCorps;
        return Organize(world, command.IssuerId, null, command.CityIds, command.GovernorId, new(command.Money, command.Food),
            command.Delegation, geography, rules, military, events);
    }

    private static CommandRejection Organize(WorldMutation world, int owner, CorpsState? child, ImmutableArray<int> cityIds,
        int? requestedGovernor, CorpsTreasury treasury, CorpsDelegation delegation, PersonnelRulebook geography,
        GovernanceRulebook rules, MilitaryRulebook? military, List<DomainEvent> events)
    {
        var force = world.Forces[owner];
        if (cityIds.IsDefaultOrEmpty || !CorpsDelegations.Valid(world, owner, delegation, military) ||
            force.LeaderId is not int rulerId || !world.Officers.TryGetValue(rulerId, out var ruler))
            return CommandRejection.InvalidCorps;
        var root = ResourceAccounts.Root(world, owner);
        int? rulerPlace = PersonnelLocations.ServicePlace(world, ruler);
        var cities = cityIds.ToHashSet();
        if (cities.Count != cityIds.Length ||
            cities.Any(id => !world.Settlements.TryGetValue(id, out var city) ||
                !CorpsTerritoryPlan.CanAssignCity(city, root, child?.Id, rulerPlace)) ||
            !world.Settlements.Values.Any(s => !cities.Contains(s.Id) &&
                CorpsTerritoryPlan.CanAssignCity(s, root, child?.Id, null))) return CommandRejection.InvalidCorps;

        var territory = CorpsTerritoryPlan.ForCities(world.Settlements.Values, geography.RegionCities,
            owner, child?.Id, cities, rulerPlace);
        // Service determines membership even during a mission. A field officer must also end up in this corps.
        var candidates = world.OwnedOfficers(owner).Where(p => p.IsServing && p.Id != rulerId && p.Status != OfficerStatus.Ruler &&
            PersonnelLocations.ServicePlace(world, p) is int home && home != rulerPlace && territory.Assigned.Contains(home) &&
            (p.UnitId is not int unit || territory.Assigns(world.Units[unit], child?.Id))).ToArray();
        var leader = requestedGovernor is int selected ? candidates.FirstOrDefault(p => p.Id == selected) :
            rules.SelectGovernor(candidates, world.AbilitiesFor(candidates));
        if (leader is null) return CommandRejection.PersonUnavailable;

        long money = (long)treasury.Money - (child?.Treasury.Money ?? 0);
        long food = (long)treasury.Food - (child?.Treasury.Food ?? 0);
        if (money > root.Treasury.Money || food > root.Treasury.Food) return CommandRejection.InsufficientFunds;
        if (root.Treasury.Money - money > uint.MaxValue || root.Treasury.Food - food > uint.MaxValue)
            return CommandRejection.ResourceOverflow;

        int id = child?.Id ?? world.AllCorps.Keys.Max() + 1;
        var transfer = new CorpsTransfer(root);
        transfer.Reorganize(world, territory, id, child is null);
        if (child is null) world.AddCorps(new(id, owner, leader.Id, treasury) { Delegation = delegation });
        else world.Replace(child with { LeaderId = leader.Id, Treasury = treasury, Delegation = delegation });
        transfer.Apply(world);
        GovernanceMaintenance.AppointGovernor(world, force, child?.LeaderId, leader);
        world.Replace(root with { Treasury = new((uint)(root.Treasury.Money - money), (uint)(root.Treasury.Food - food)) });
        ReportTransfer(world, root.Id, id, money, food, child is null ? "corps-created" : "corps-changed", events);
        var repair = transfer.Repair(world, rules, events);
        if (repair != CommandRejection.None) return repair;

        var ordered = cities.Order().ToImmutableArray();
        if (child is null) events.Add(new CorpsCreatedEvent(world.Clock, owner, id, leader.Id, ordered));
        else
        {
            if (child.Delegation != delegation)
                events.Add(new CorpsDelegationChangedEvent(world.Clock, owner, id, child.Delegation, delegation, "ordered"));
            events.Add(new CorpsChangedEvent(world.Clock, owner, id, leader.Id, ordered));
        }
        return CommandRejection.None;
    }

    private static void ReportTransfer(WorldMutation world, int source, int target, long money, long food,
        string reason, List<DomainEvent> events)
    {
        foreach (var resource in new[] { ResourceKind.Money, ResourceKind.Food })
        {
            long amount = resource == ResourceKind.Money ? money : food;
            ResourceAccounts.Report(world, new(ResourceOwnerKind.Corps, source), resource, reason, target, -amount, -amount, events);
            ResourceAccounts.Report(world, new(ResourceOwnerKind.Corps, target), resource, reason, source, amount, amount, events);
        }
    }

    internal static CommandRejection Dissolve(WorldMutation world, DissolveCorpsCommand command, List<DomainEvent> events)
    {
        if (!world.Corps.TryGetValue(command.CorpsId, out var source) || source.OwnerId != command.IssuerId)
            return CommandRejection.InvalidCorps;
        return Dissolve(world, source, events);
    }

    internal static CommandRejection Dissolve(WorldMutation world, CorpsState source, List<DomainEvent> events)
    {
        if (source.IsRoot || source.LeaderId == world.Forces[source.OwnerId].LeaderId) return CommandRejection.InvalidCorps;
        var root = ResourceAccounts.Root(world, source.OwnerId);
        if (!GovernanceMaintenance.CanMerge(root, source)) return CommandRejection.ResourceOverflow;

        world.Replace(root with { Treasury = new(root.Treasury.Money + source.Treasury.Money, root.Treasury.Food + source.Treasury.Food) });
        ReportTransfer(world, source.Id, root.Id, source.Treasury.Money, source.Treasury.Food, "corps-dissolved", events);
        GovernanceMaintenance.MergeIntoRoot(world, source, root.Id, events);
        return CommandRejection.None;
    }
}
