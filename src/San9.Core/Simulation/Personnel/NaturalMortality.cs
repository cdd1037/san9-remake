using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record NaturalSuccessionEventSession(int RulerId, int ForceId, ImmutableArray<int> RemainingOfficerIds) : EventSession
{
    public override ResolutionStage Stage => ResolutionStage.QuarterMortality;
    public override int RespondingForceId => ForceId;
}

public sealed record NaturalSuccessionPrompt(int RulerId, int RespondingForceId, ImmutableArray<int> CandidateIds);
public sealed record ChooseNaturalSuccessorCommand(Guid CommandId, int IssuerId, long Sequence,
    [property: JsonRequired] int RulerId, [property: JsonRequired] int? SuccessorId) : GameCommand(CommandId, IssuerId, Sequence);

public static class NaturalMortality
{
    public static bool Enabled(SimulationState simulation, CompanionSettings companion) =>
        simulation.NaturalDeathsEnabled && !companion.InfiniteLifespan;

    public static int Chance(int year, OfficerState person)
    {
        if (person.BirthYear == 0) return 0;
        long age = GameYear.InclusiveYears(person.BirthYear, year);
        return age >= 100 ? 100 : (int)Math.Clamp(3 * (age - 6L * person.LifespanTier - 35), 0, 100);
    }

    internal static void Apply(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        if (!Enabled(world.Simulation, world.Companion) || world.Clock.DayNumber - world.Simulation.Started.DayNumber < 360) return;
        // Only reigning player rulers move to the end. A succession cannot reorder this quarter's list.
        var candidates = world.Officers.Values
            .Where(p => p.Status is not (OfficerStatus.Dead or OfficerStatus.Special) && p.BirthYear != 0)
            .OrderBy(p => p.Status == OfficerStatus.Ruler && p.OwnerId is int owner && PlayerControls(world, owner))
            .ThenBy(p => p.Id).Select(p => p.Id).ToImmutableArray();
        Continue(world, rules, candidates, events);
    }

    private static bool PlayerControls(WorldMutation world, int forceId) =>
        world.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player);

    private static bool NeedsPlayerChoice(WorldMutation world, OfficerState ruler, int owner) =>
        world.Forces[owner].LeaderId == ruler.Id && PlayerControls(world, owner) &&
        ForceLifecycle.HasCity(world, owner) && RulerSuccession.HasCandidate(world, ruler);

    private static void Continue(WorldMutation world, SimulationRules rules, ImmutableArray<int> candidates, List<DomainEvent> events)
    {
        for (int index = 0; index < candidates.Length; index++)
        {
            int id = candidates[index];
            if (!world.Officers.TryGetValue(id, out var person) || person.Status is OfficerStatus.Dead or OfficerStatus.Special ||
                person.OwnerId is int owner && world.Forces[owner].IsBarbarian) continue;
            if (world.NextRandom("personnel-natural-death") % 100 >= (ulong)Chance(world.Clock.Year, person)) continue;
            if (person.OwnerId is int force && NeedsPlayerChoice(world, person, force))
            {
                world.SetSimulation(world.Simulation with
                {
                    Boundary = SimulationBoundary.AwaitingDecision,
                    PendingEvent = new NaturalSuccessionEventSession(id, force, candidates[(index + 1)..])
                });
                return;
            }
            OfficerDeath.Resolve(world, id, OfficerDeathCause.Natural, rules, events, afterDailyCommands: false);
            if (!ResolutionPipeline.CheckTerminal(world, events)) return;
        }
    }

    internal static CommandRejection Respond(WorldMutation world, ChooseNaturalSuccessorCommand command,
        SimulationRules rules, List<DomainEvent> events)
    {
        if (world.Simulation.PendingEvent is not NaturalSuccessionEventSession pending ||
            pending.RulerId != command.RulerId || pending.ForceId != command.IssuerId ||
            command.SuccessorId is int chosen && !RulerSuccession.IsCandidate(world, pending.RulerId, chosen))
            return CommandRejection.InvalidDecision;
        world.SetSimulation(world.Simulation with { PendingEvent = null, Boundary = SimulationBoundary.Stable });
        OfficerDeath.Resolve(world, pending.RulerId, OfficerDeathCause.Natural, rules, events,
            afterDailyCommands: false, successorId: command.SuccessorId);
        if (ResolutionPipeline.CheckTerminal(world, events)) Continue(world, rules, pending.RemainingOfficerIds, events);
        return CommandRejection.None;
    }

    internal static void ValidatePending(WorldMutation world)
    {
        if (world.Simulation.PendingEvent is not NaturalSuccessionEventSession pending) return;
        if (!world.Clock.Boundary.Quarter || world.Clock.DayNumber - world.Simulation.Started.DayNumber < 360 ||
            world.Simulation.ActiveControl != world.Simulation.Controls.Length ||
            !world.Officers.TryGetValue(pending.RulerId, out var ruler) || ruler.OwnerId != pending.ForceId ||
            !NeedsPlayerChoice(world, ruler, pending.ForceId) || pending.RemainingOfficerIds.IsDefault ||
            pending.RemainingOfficerIds.Distinct().Count() != pending.RemainingOfficerIds.Length ||
            pending.RemainingOfficerIds.Any(id => id == ruler.Id || !world.Officers.ContainsKey(id)))
            throw new ArgumentException("Invalid natural succession decision.");
    }
}
