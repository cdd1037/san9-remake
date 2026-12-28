using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record OfficeAssignment(int OfficerId, int? OfficeId);
public sealed record AssignOfficesCommand(Guid CommandId, int IssuerId, long Sequence, ImmutableArray<OfficeAssignment> Assignments)
    : GameCommand(CommandId, IssuerId, Sequence);
public sealed record OfficeAssignedEvent(GameClock Clock, int ForceId, int OfficerId, int? PreviousId, int? OfficeId) : DomainEvent;

internal static class PersonnelOffices
{
    internal static CommandRejection Eligibility(WorldMutation world, AssignOfficesCommand command, GovernanceRulebook rules,
        out int? overCapacityUnit)
    {
        overCapacityUnit = null;
        if (command.Assignments.IsDefaultOrEmpty || command.Assignments.Any(a => a is null) ||
            command.Assignments.Select(a => a.OfficerId).Distinct().Count() != command.Assignments.Length)
            return CommandRejection.InvalidTask;
        var force = world.Forces[command.IssuerId];
        foreach (var assignment in command.Assignments)
        {
            if (!world.Officers.TryGetValue(assignment.OfficerId, out var person)) return CommandRejection.UnknownPerson;
            if (!AppointmentRules.IsSubordinate(person, force))
                return CommandRejection.PersonUnavailable;
            if (assignment.OfficeId is int office && (!rules.Offices.TryGetValue(office, out var definition) ||
                !rules.CanAppoint(force.RankId, definition))) return CommandRejection.InvalidOffice;
        }
        var assignments = command.Assignments.ToDictionary(a => a.OfficerId, a => a.OfficeId);
        var occupied = new HashSet<int>();
        foreach (var person in world.OwnedOfficers(force.Id).Where(p => p.IsServing))
            if (assignments.GetValueOrDefault(person.Id, person.OfficeId) is int id && !occupied.Add(id))
                return CommandRejection.InvalidOffice;
        overCapacityUnit = OverCapacityUnit(world, assignments, rules);
        return overCapacityUnit is null
            ? CommandRejection.None : CommandRejection.UnitOverCapacity;
    }

    // Check the final roster so a replacement commander may take over in the same batch.
    private static int? OverCapacityUnit(WorldMutation world, IReadOnlyDictionary<int, int?> changes, GovernanceRulebook rules)
    {
        foreach (int id in changes.Keys.Select(k => world.Officers[k].UnitId).OfType<int>().Distinct().Order())
        {
            var unit = world.Units[id];
            if (unit.CommanderId is not int current) continue;
            var force = world.Forces[unit.OwnerId];
            uint prior = CommanderCapacity.Read(force, world.Officers[current], rules);
            var members = world.ServingUnitMembers(id).Where(p => p.OwnerId == unit.OwnerId)
                .Select(p => changes.TryGetValue(p.Id, out int? office) ? p with { OfficeId = office } : p).ToArray();
            var leader = rules.SelectCommander(members, world.AbilitiesFor(members));
            if (CommanderCapacity.Read(force, leader, rules) < Math.Min(prior, unit.Soldiers)) return id;
        }
        return null;
    }

    internal static CommandRejection Apply(WorldMutation world, AssignOfficesCommand command, GovernanceRulebook rules,
        List<DomainEvent> events)
    {
        var rejection = Eligibility(world, command, rules, out _);
        if (rejection != CommandRejection.None) return rejection;
        foreach (var assignment in command.Assignments.OrderBy(a => a.OfficerId))
        {
            var person = world.Officers[assignment.OfficerId];
            var office = assignment.OfficeId is int id ? rules.Offices[id] : null;
            int oldBonus = person.OfficeId is int oldId ? rules.Offices[oldId].LoyaltyBonus : 0;
            world.Replace(person with { OfficeId = assignment.OfficeId });
            RecruitmentRules.SetLoyalty(world, person.Id, command.IssuerId,
                Math.Clamp(person.Loyalty + (office?.LoyaltyBonus ?? 0) - oldBonus, 0, 255), "office-assigned", events);
            events.Add(new OfficeAssignedEvent(world.Clock, command.IssuerId, person.Id, person.OfficeId, assignment.OfficeId));
        }
        return CommandRejection.None;
    }
}
