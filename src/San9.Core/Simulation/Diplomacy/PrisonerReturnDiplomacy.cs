using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record ReturnPrisonerCommand(Guid CommandId, int IssuerId, long Sequence, int OfficerId,
    int TargetForceId, int PrisonerId) : GameCommand(CommandId, IssuerId, Sequence);
public sealed record PrisonerReturnMission([property: JsonRequired] int TargetForceId,
    [property: JsonRequired] int PrisonerId)
{
    [JsonIgnore] public CompensationOffer? Offer { get; init; }
}
public sealed record PrisonerReturnPrompt(Guid TaskId, int Step, int RespondingForceId, int RequesterForceId,
    int TargetForceId, int PrisonerId, CompensationOffer? Offer);
public sealed record CompensationQuotedEvent(GameClock Clock, Guid TaskId, CompensationOffer Offer) : DomainEvent;
public sealed record PrisonerReturnResolvedEvent(GameClock Clock, Guid TaskId, int PrisonerId,
    CompensationOffer Offer, bool Accepted, uint Received, uint Spent) : DomainEvent;

internal static class PrisonerReturnDiplomacy
{
    internal const string Kind = "diplomacy-prisoner-return";
    internal static CommandAdvice Advice(WorldMutation world, int force, int actor, int target, int prisoner, SimulationRules rules)
    {
        var rejection = Eligibility(world, force, actor, target, prisoner, rules);
        if (rejection != CommandRejection.None) return new(rejection, null, AdviserOpinion.Unavailable);
        if (Player(world, target)) return AdviserJudgment.Unpredictable(world, force);
        bool available = CanNegotiate(world, force, actor, target, prisoner, rules);
        return AdviserJudgment.Evaluate(world, force, ConditionalRandomPurpose.PrisonerReturn, actor, prisoner, available ? 100 : 0);
    }
    internal static bool Player(WorldMutation world, int force) => world.Simulation.Controls.Any(c =>
        c.ForceId == force && c.Kind == ControllerKind.Player);

    internal static CommandRejection Eligibility(WorldMutation world, int force, int actor, int target, int prisoner, SimulationRules rules)
    {
        if (!GiftDiplomacy.Target(world, force, target) || !PrisonerCompensation.IsHeld(world, prisoner, force, target))
            return CommandRejection.InvalidTask;
        if (!PersonnelMissions.CanStartMission(world, force, actor, rules.Military)) return CommandRejection.PersonUnavailable;
        var origin = world.Settlements[world.Officers[actor].SettlementId!.Value];
        if (ResourceAccounts.Resolve(world, force, origin.CorpsId).Id != ResourceAccounts.Root(world, force).Id) return CommandRejection.InvalidCorps;
        if (!rules.Personnel.Places.ContainsKey(origin.Id) || !DiplomacyJourney.TryRulerDestination(world, target, rules, out _, out _) ||
            !CanRecover(world, prisoner, rules)) return CommandRejection.NoDestination;
        return CommandRejection.None;
    }

    internal static CommandRejection Start(WorldMutation world, CommandContext context, ReturnPrisonerCommand command,
        SimulationRules rules, List<DomainEvent> events)
    {
        var plan = MissionPreparation.Prepare(world, command, rules, out var rejection);
        if (plan is null) return rejection;
        var actor = world.Officers[command.OfficerId];
        var task = new PersistentTask(command.CommandId, Kind, context.ControllerId, command.IssuerId,
            actor.Id, plan.Origin, world.Clock, plan.Arrival, 0, command.Sequence)
        {
            Journey = new(plan.Destination, null, null) { Route = plan.Route },
            PrisonerReturn = new(command.TargetForceId, command.PrisonerId)
        };
        world.Replace(actor with { Acted = true });
        world.SetSimulation(world.Simulation with { Tasks = world.Simulation.Tasks.Add(task) });
        events.Add(new TaskStartedEvent(task));
        return CommandRejection.None;
    }

    private static int? Origin(WorldMutation world, OfficerState person, SimulationRules rules) =>
        person.SettlementId ?? (person.UnitId is int id ? rules.Military?.RegionAt(world.Units[id].Position) : null);

    internal static bool CanRecover(WorldMutation world, int id, SimulationRules rules) =>
        world.Officers.TryGetValue(id, out var person) && Origin(world, person, rules) is int origin &&
        rules.Personnel.Places.ContainsKey(origin) && (world.Settlements.Values.Any(s => s.OwnerId == person.OwnerId &&
            s.CanHostPersons && s.Durability > 0 && rules.Personnel.Places.ContainsKey(s.Id)) ||
            !world.Forces.Values.Any(f => f.LeaderId == id) && PersonnelRelocation.Destinations(world, origin, rules.Personnel).Length > 0);

    internal static bool Valid(WorldMutation world, PersistentTask task, SimulationRules rules) =>
        task.PrisonerReturn is { } mission && GiftDiplomacy.Target(world, task.ForceId, mission.TargetForceId) &&
        PrisonerCompensation.IsHeld(world, mission.PrisonerId, task.ForceId, mission.TargetForceId) &&
        CanRecover(world, mission.PrisonerId, rules) && (mission.Offer is not { } offer ||
            offer.Kind == CompensationKind.Refuse || PrisonerCompensation.Payable(world, task.ForceId, mission.TargetForceId, offer, rules.Treasures) &&
            (offer.PrisonerId is not int other || CanRecover(world, other, rules)));

    internal static long SalaryReserve(WorldMutation world, int force, SimulationRules rules)
    {
        long salaries = world.Officers.Values.Where(p => p.IsServing && p.Status != OfficerStatus.Ruler && p.OwnerId == force &&
            ResourceAccounts.Resolve(world, force, PersonnelLocations.Corps(world, p)).Id == ResourceAccounts.Root(world, force).Id)
            .Sum(p => (long)(p.OfficeId is int office ? rules.Economy.Salaries.Single(s => s.OfficeId == office).Amount : 1));
        return checked(salaries * DiplomacyMath.PrisonerSalaryReserveXuns(world.Clock.Month, world.Clock.Day));
    }

    internal static bool Accept(WorldMutation world, PersistentTask task, SimulationRules rules)
    {
        var mission = task.PrisonerReturn!;
        return Accept(world, task.ForceId, task.OfficerId, mission.TargetForceId, mission.PrisonerId, mission.Offer!, rules);
    }

    internal static bool CanNegotiate(WorldMutation world, int force, int actor, int target, int prisoner, SimulationRules rules) =>
        Accept(world, force, actor, target, prisoner,
            PrisonerCompensation.Quote(world, force, actor, target, prisoner, rules.Treasures), rules);

    private static bool Accept(WorldMutation world, int force, int actor, int target, int prisoner,
        CompensationOffer offer, SimulationRules rules)
    {
        uint Value() => PrisonerCompensation.Value(world, force, actor, target, prisoner);
        return offer.Kind switch
        {
            CompensationKind.Free => true,
            CompensationKind.Prisoner => PrisonerCompensation.AcceptExchange(world.Officers[prisoner],
                world.Officers[offer.PrisonerId!.Value]),
            CompensationKind.Money => DiplomacyMath.AcceptPrisonerRansom(offer.Money, Value(),
                ResourceAccounts.Root(world, force).Treasury.Money, SalaryReserve(world, force, rules)),
            CompensationKind.Treasure => DiplomacyMath.AcceptPrisonerTreasure(rules.Treasures.Items[offer.TreasureId!.Value].LoyaltyBonus, Value()),
            _ => false
        };
    }

    internal static void Finish(WorldMutation world, PersistentTask task, bool accepted, SimulationRules rules, List<DomainEvent> events)
    {
        task = DiplomacyJourney.AtRuler(world, task, task.PrisonerReturn!.TargetForceId, rules);
        List<DomainEvent> consequences = [];
        var mission = task.PrisonerReturn!;
        var offer = mission.Offer!;
        uint received = 0;
        if (accepted)
        {
            // All destinations and ownership were revalidated before entering the effect path.
            DiplomacySettlement.Recover(world, task, mission.PrisonerId, rules, consequences);
            (received, _) = DiplomacySettlement.Pay(world, task, mission.TargetForceId, offer, rules, "prisoner-compensation", consequences);
            if (offer.Kind == CompensationKind.Free)
            {
                var force = world.Forces[mission.TargetForceId];
                world.Replace(force with { BaseTrust = Math.Min(1000, force.BaseTrust + 2) });
            }
            DiplomacySettlement.Grow(world, task.OfficerId, consequences);
        }
        else ForceRelations.Change(world, task.ForceId, mission.TargetForceId, -5, null, consequences, notify: true);
        events.Add(new PrisonerReturnResolvedEvent(world.Clock, task.Id, mission.PrisonerId, offer, accepted,
            received, accepted ? offer.Money - received : 0));
        events.AddRange(consequences);
        PersonnelReturns.Start(world, task, rules.Personnel, events, world.CurrentDateCountdownConsumed);

    }
}

internal sealed class PrisonerReturnRule(SimulationRules rules) : TaskRule
{
    internal override TaskResolutionPhase Phase => TaskResolutionPhase.XunBoundary;
    internal override bool SupportsResolutionStep(int step) => step is 0 or 1;
    internal override bool HasValidPayload(PersistentTask task) => task.Gift is null && task.Reinforcements is null &&
        task.PrisonerReturn is { TargetForceId: >= 0, PrisonerId: >= 0 } mission && mission.TargetForceId != task.ForceId &&
        (task.ResolutionStep == 0 ? mission.Offer is null : mission.Offer is { IsValid: true }) && task.Journey is
        { TargetOfficerId: null, SuccessRoll: null, ReturnLeg: null,
          UnitStrategy: null, Burn: null, Seize: null, Gossip: null } && DiplomacyJourney.HasValidSchedule(task);
    internal override bool Validate(WorldMutation world, PersistentTask task) => HasValidPayload(task) && PrisonerReturnDiplomacy.Valid(world, task, rules);
    internal override int? DecisionRecipient(WorldMutation world, PersistentTask task)
    {
        var mission = task.PrisonerReturn!;
        if (task.ResolutionStep == 1 && mission.Offer!.Kind is CompensationKind.Free or CompensationKind.Refuse) return null;
        int respondent = task.ResolutionStep == 0 ? mission.TargetForceId : task.ForceId;
        return respondent;
    }
    internal override bool AcceptsResponse(WorldMutation world, PersistentTask task, RespondDailyTaskCommand response) =>
        response.CommunitySearch is null && response.SearchConflict is null && (
        task.ResolutionStep == 1 ? response.Offer is null : !response.Accept ? response.Offer is null :
        response.Offer is { IsValid: true } offer && (offer.Kind == CompensationKind.Refuse ||
            PrisonerCompensation.Payable(world, task.ForceId, task.PrisonerReturn!.TargetForceId, offer, rules.Treasures) &&
            (offer.PrisonerId is not int prisoner || PrisonerReturnDiplomacy.CanRecover(world, prisoner, rules))));
    internal override PersistentTask? ResolveResponse(WorldMutation world, PersistentTask task, RespondDailyTaskCommand response,
        List<DomainEvent> events) => task.ResolutionStep == 0
        ? Quote(world, task, response.Accept ? response.Offer! : new(CompensationKind.Refuse, 0, null, null), events)
        : Resolve(world, task, response.Accept, events);
    internal override PersistentTask? Resolve(WorldMutation world, PersistentTask task, bool? accept, List<DomainEvent> events)
    {
        var mission = task.PrisonerReturn!;
        if (task.ResolutionStep == 0) throw new InvalidOperationException("A prisoner return requires a counteroffer response.");
        bool accepted = mission.Offer!.Kind == CompensationKind.Free ||
            mission.Offer.Kind != CompensationKind.Refuse && (accept ?? throw new InvalidOperationException("A priced prisoner return requires an acceptance response."));
        PrisonerReturnDiplomacy.Finish(world, task, accepted, rules, events);
        return null;
    }
    private static PersistentTask Quote(WorldMutation world, PersistentTask task, CompensationOffer offer, List<DomainEvent> events)
    {
        events.Add(new CompensationQuotedEvent(world.Clock, task.Id, offer));
        return task with { PrisonerReturn = task.PrisonerReturn! with { Offer = offer } };
    }
}
