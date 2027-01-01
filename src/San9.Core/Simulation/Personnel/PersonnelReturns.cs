using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

internal sealed record PersonnelReturnContext(string ControllerId, int ForceId, long Sequence,
    bool DiplomaticEnvoy = false, ReinforcementTroops? Reinforcements = null, ReturnCargo? Cargo = null)
{
    internal static PersonnelReturnContext FromTask(PersistentTask task, int officerId, bool interrupted = false) => new(
        task.ControllerId, task.ForceId, task.Sequence, officerId == task.OfficerId &&
            (DiplomacyJourney.IsDiplomatic(task) || task.Journey?.ReturnLeg?.DiplomaticEnvoy == true), task.Reinforcements,
        officerId == task.OfficerId ? interrupted ? ReturningResources.From(task) : task.ReturnCargo : null);
}

internal static class PersonnelReturns
{
    internal const string Kind = "personnel-return";

    internal static void GroupClosingArrivals(WorldMutation world, GovernanceRulebook governance,
        List<DomainEvent> events, int firstReturn)
    {
        // Only actual late merges participate. Earlier daily arrivals can share the same calendar date.
        var groups = events.Skip(firstReturn).OfType<PersonnelReturnedEvent>()
            .GroupBy(e => (e.Arrival.ForceId, e.DestinationId)).OrderBy(g => g.Key.DestinationId);
        foreach (var group in groups)
        {
            var home = world.Settlements[group.Key.DestinationId];
            var people = group.Select(e => world.Officers[e.OfficerId]).ToArray();
            var ordered = governance.OrderCommanders(people, world.AbilitiesFor(people));
            events.Add(new PersonnelReturnGroupEvent(world.Clock, group.Key.ForceId, home.Id, home.CorpsId,
                world.Forces[group.Key.ForceId].LeaderId, [.. ordered.Select(p => p.Id)]));
        }
    }

    internal static SettlementState TransportDestination(WorldMutation world, UnitState unit, SettlementState arrival,
        MilitaryRulebook military) =>
        unit.ServicePlaceId is int id && world.Settlements.TryGetValue(id, out var source) &&
        source.OwnerId == unit.OwnerId && source.CanHostPersons && !source.IsDestroyed && source.Durability > 0 &&
        source.Facility?.BuilderUnitId is null && military.TryPlace(source, out _) &&
        world.UnitMembers(unit.Id).Any(p => p.IsServing) && SettlementOperations.Available(world, arrival, military)
            ? source : arrival;

    internal static void FromTransport(WorldMutation world, int personId, UnitState unit, int arrivalId,
        SettlementState home, MilitaryRulebook military, List<DomainEvent> events)
    {
        long sequence = world.Simulation.NextSequence;
        var context = new PersonnelReturnContext("system", unit.OwnerId, sequence);
        world.SetSimulation(world.Simulation with { NextSequence = checked(sequence + 1) });
        var route = new PersonnelRoute(unit.Position, military.Place(home).Position, false);
        // Transport arrival follows the daily countdown pass; a new return starts counting on the next date.
        Schedule(world, context, personId, arrivalId, home.Id, route.Days, world.CurrentDateCountdownConsumed, events, route, true, home.CorpsId);
    }

    internal static void FromField(WorldMutation world, int personId, WorldPosition origin, SimulationRules rules,
        List<DomainEvent> events, bool afterDailyCommands = true)
    {
        var person = world.Officers[personId];
        var home = BattleRetreat.Destination(world, person, origin, null, rules.Military!);
        if (home is null)
        {
            BattlePersonnel.Displace(world, personId, origin, rules.Personnel, rules.Military!, events);
            return;
        }
        PersonnelTransitions.CancelMissions(world, personId, "unit-defected", events, rules.Personnel, afterDailyCommands, preservePersonTargets: true);
        world.Replace(world.Officers[personId] with { UnitId = null, SettlementId = home.Id, RegionId = null, TacticCooldown = 0 });
        long sequence = world.Simulation.NextSequence;
        var context = new PersonnelReturnContext("system", person.OwnerId!.Value, sequence);
        world.SetSimulation(world.Simulation with { NextSequence = checked(sequence + 1) });
        Schedule(world, context, personId, home.Id, home.Id, BattleRetreat.Days(origin, rules.Military!.Place(home).Position),
            afterDailyCommands, events, new(origin, rules.Military.Place(home).Position, false), true, home.CorpsId);
    }

    internal static void Repatriate(WorldMutation world, int personId, SettlementState previousHome, PersonnelReturnContext context,
        PersonnelRulebook places, List<DomainEvent> events, bool afterDailyCommands = true)
    {
        int origin = previousHome.Id;
        int corps = previousHome.CorpsId ?? ResourceAccounts.Root(world, previousHome.OwnerId!.Value).Id;
        var person = world.Officers[personId];
        var journey = world.TasksFor(personId).FirstOrDefault(t => t.Journey is not null);
        PersonnelTransitions.CancelMissions(world, personId, "service-place-lost", events, places, afterDailyCommands,
            preserveReinforcements: true, preservePersonTargets: true);
        if (journey is not null)
        {
            Start(world, journey, places, events, afterDailyCommands, interrupted: true, previousCorps: corps);
            return;
        }
        var home = PersonnelLocations.ReturnHome(world, person.OwnerId!.Value, corps, s => places.Places.ContainsKey(s.Id),
            s => PersonnelLocations.Route(world, places, origin, s.Id).Days);
        if (home is null) { BattlePersonnel.DisplaceAtPlace(world, personId, origin, places, events); return; }
        context = context with { ForceId = person.OwnerId!.Value, ControllerId = "system" };
        var route = PersonnelLocations.Route(world, places, origin, home.Id);
        Schedule(world, context, personId, origin, home.Id, route.Days, afterDailyCommands, events, route);
    }

    internal static void Start(WorldMutation world, PersistentTask previous, PersonnelRulebook places,
        List<DomainEvent> events, bool afterDailyCommands, int? companionId = null, bool arrived = false,
        bool interrupted = false, int? previousCorps = null)
    {
        int officerId = companionId ?? previous.OfficerId;
        var person = world.Officers[officerId];
        if (!person.IsServing || person.OwnerId != previous.ForceId)
        {
            if (interrupted || previous.ReturnCargo is not null) ReturningResources.Lose(world, previous, "cargo-executor-lost", events);
            ReinforcementTransport.Disband(world, previous, "reinforcement-executor-lost", events);
            return;
        }
        int from = previous.Journey!.DestinationPlaceId;
        var origin = previous.Journey.Route.Destination;
        int DistanceTo(int destination) => PersonnelRulebook.JourneyDays(origin, PersonnelLocations.Position(world, places, destination));
        var home = person.SettlementId is int id && world.Settlements.TryGetValue(id, out var current) &&
            current.OwnerId == person.OwnerId && PersonnelLocations.CanReceive(current) && places.Places.ContainsKey(id)
            ? current : PersonnelLocations.ReturnHome(world, previous.ForceId,
                PersonnelLocations.ReturnCorps(world, person, previousCorps ?? previous.Journey.ReturnLeg?.CorpsId),
                s => places.Places.ContainsKey(s.Id), s => DistanceTo(s.Id));
        if (home is null)
        {
            if (interrupted || previous.ReturnCargo is not null) ReturningResources.Lose(world, previous, "cargo-no-home", events);
            ReinforcementTransport.Disband(world, previous, "reinforcement-no-home", events);
            BattlePersonnel.DisplaceAtPlace(world, person.Id, from, places, events);
            return;
        }
        if (interrupted && previous.Journey.ReturnLeg is null)
            events.Add(new PersonnelJourneyInterruptedEvent(world.Clock, previous.Id, previous.ForceId,
                person.Id, previous.Kind, previous.Journey.UnitStrategy?.Strategy, home.Id, previousCorps ?? PersonnelLocations.Corps(world, person)));
        int days = DistanceTo(home.Id);
        // A completed visit to a moving target has no remaining outbound leg to deduct from the return.
        if (companionId is null && !arrived)
        {
            bool roundedOutbound = previous.Kind == PersonnelMissions.SearchKind || DiplomacyJourney.IsDiplomatic(previous);
            long remaining = PersonnelJourneyTiming.RemainingDays(previous, world.Clock, afterDailyCommands)!.Value;
            if (roundedOutbound)
            {
                int rounded = Math.Max(10, (days + 9) / 10 * 10);
                if (rounded >= remaining) days = Math.Min(days, rounded - (int)remaining);
            }
            else if (days >= remaining) days -= (int)remaining;
        }
        Schedule(world, PersonnelReturnContext.FromTask(previous, person.Id, interrupted), person.Id, from, home.Id, days, afterDailyCommands, events,
            new(origin, PersonnelLocations.Position(world, places, home.Id), false),
            previous.Journey.Route.FieldDestination || previous.Journey.ReturnLeg?.FieldTravel == true);
    }

    internal static int DueOffset(GameClock start, int days, bool afterDailyCommands)
    {
        if (!afterDailyCommands) return Math.Max(0, days - 1);
        // Only the xun closing pass can pick up a newly created, zero-day return.
        return days == 0 && !start.NextDay().IsXunBoundary ? 1 : days;
    }

    internal static void Schedule(WorldMutation world, PersonnelReturnContext context, int officerId, int from, int destination,
        int days, bool afterDailyCommands, List<DomainEvent> events, PersonnelRoute route, bool fieldTravel = false, int? corpsId = null)
    {
        var due = world.Clock;
        int offset = DueOffset(world.Clock, days, afterDailyCommands);
        for (int day = 0; day < offset; day++) due = due.NextDay();
        Guid id = world.AllocateTaskId();
        var task = new PersistentTask(id, Kind, context.ControllerId, context.ForceId, officerId, destination,
            world.Clock, due, 0, context.Sequence)
        {
            Journey = new(destination, null, null)
            {
                Route = route,
                ReturnLeg = new(from, days, afterDailyCommands)
                {
                    FieldTravel = fieldTravel, CorpsId = corpsId,
                    DiplomaticEnvoy = context.DiplomaticEnvoy
                }
            },
            Reinforcements = context.Reinforcements, ReturnCargo = context.Cargo
        };
        world.Replace(world.Officers[officerId] with { SettlementId = destination, RegionId = null, Acted = true, IsCommander = false });
        world.SetSimulation(world.Simulation with { Tasks = world.Simulation.Tasks.Add(task) });
        events.Add(new TaskStartedEvent(task));
    }
}

internal sealed class PersonnelReturnRule(PersonnelRulebook places, bool closing = false) : TaskRule
{
    internal override bool HasValidPayload(PersistentTask task) => task.Journey is
        { TargetOfficerId: null, SuccessRoll: null, Route: { FieldDestination: false },
          UnitStrategy: null, Burn: null, Seize: null, Gossip: null, ReturnLeg: { } leg } journey &&
        journey.DestinationPlaceId == task.OriginSettlementId && leg.OriginPlaceId >= 0 &&
        leg.CountdownDays >= 0 && leg.CorpsId is not < 0 &&
        task.Due.DayNumber - task.Started.DayNumber == PersonnelReturns.DueOffset(task.Started, leg.CountdownDays, leg.AfterDailyCommands);
    internal override bool Validate(WorldMutation world, PersistentTask task) => HasValidPayload(task);
    internal override void Complete(WorldMutation world, PersistentTask task, List<DomainEvent> events)
    {
        ReinforcementTransport.Arrive(world, task, places, events);
        ReturningResources.Deliver(world, task, events);
        // The xun closing pass reports the whole receiving garrison separately.
        events.Add(new PersonnelReturnedEvent(world.Clock, task.OfficerId, task.OriginSettlementId,
            new(task.ForceId, world.Forces[task.ForceId].LeaderId, task.Sequence, !closing && world.Clock == task.Due,
                PersonnelLocations.Corps(world, world.Officers[task.OfficerId]))));
    }
}

public sealed record PersonnelArrivalOccurrence(int ForceId, int? RulerId, long Sequence, bool Notify, int? SourceCorpsId);
public sealed record PersonnelJourneyInterruptedEvent(GameClock Clock, Guid TaskId, int ForceId, int OfficerId,
    string MissionKind, UnitStrategyKind? Strategy, int DestinationId, int? CorpsId) : DomainEvent;
public abstract record PersonnelArrivalEvent(GameClock Clock, int OfficerId, int DestinationId, PersonnelArrivalOccurrence Arrival) : DomainEvent;
public sealed record PersonnelReturnedEvent(GameClock Clock, int OfficerId, int DestinationId,
    PersonnelArrivalOccurrence Arrival) : PersonnelArrivalEvent(Clock, OfficerId, DestinationId, Arrival);
public sealed record PersonnelReturnGroupEvent(GameClock Clock, int ForceId, int DestinationId, int? CorpsId,
    int? RulerId, ImmutableArray<int> OfficerIds) : DomainEvent;
