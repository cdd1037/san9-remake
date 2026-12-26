using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Domestic;

/// <summary>Uses remaining direct-corps personnel once when a player ends control.</summary>
internal static class PlayerDomesticAutomation
{
    private static readonly AiWork[] WorkOrder =
    [
        AiWork.Train, AiWork.Repair, AiWork.Commerce, AiWork.Cultivation,
        AiWork.Patrol,
    ];

    internal static void Run(SimulationEngine engine, ScenarioSessionDefinition definition, ControlSeat seat,
        AiState ai, List<DomainEvent> events, List<AiWorkReport> reports)
    {
        var companion = engine.Companion;
        var world = engine.Snapshot;
        if (seat.Kind != ControllerKind.Player || companion.PlayerCorpsAutomation != PlayerCorpsAutomationMode.DomesticAndSearch || (!companion.PlayerAutoDomesticEnabled && !companion.PlayerAutoSearchEnabled) ||
            !world.Forces.Any(f => f.Id == seat.ForceId && !f.IsEliminated && !f.IsDormant && !f.IsBarbarian)) return;
        StrategicGeography? geography = null;
        var player = new CommandContext(seat.ControllerId);
        foreach (var corps in world.Corps.Where(c => c.OwnerId == seat.ForceId && c.IsRoot)
            .OrderByDescending(c => c.IsRoot).ThenBy(c => c.Id))
        {
            var automatic = new CommandContext(CorpsControl.ControllerId(corps.Id));
            bool Submit(GameCommand command)
            {
                var result = engine.Execute(command is SearchCommand ? automatic : player, command);
                if (!result.Submission.Accepted) return false;
                events.AddRange(result.Events);
                AutomaticResponseRunner.Run(engine, events);
                return true;
            }
            if (companion.PlayerAutoDomesticEnabled)
            {
                geography ??= new StrategicGeography(definition.Content, definition.MilitaryRules, world);
                RunDomestic(engine, definition, corps, seat, ai, geography, Submit, reports);
            }
            if (companion.PlayerAutoSearchEnabled)
                reports.Add(SearchLocal(engine, corps, seat, Submit));
        }
    }

    private static void RunDomestic(SimulationEngine engine, ScenarioSessionDefinition definition, CorpsState corps,
        ControlSeat seat, AiState ai, StrategicGeography geography,
        Func<GameCommand, bool> submit, List<AiWorkReport> reports)
    {
        var world = engine.Snapshot;
        var force = ai.Forces.Single(f => f.ForceId == seat.ForceId);
        var policy = ai.Policy;
        bool advanced = world.Simulation.NewGame.Difficulty == GameDifficulty.Advanced;
        var random = new AiRandom(new StableRandom(StableRandom.DeriveSeed(world.Simulation.RunSeed,
            FormattableString.Invariant($"companion-player-domestic:{corps.Id}:{world.Clock.DayNumber}"))));
        var projection = new DomesticProjection(engine, definition.Content, corps.Id, geography, false);
        bool Develop(DevelopmentCommand development)
        {
            long sequence = engine.NextCommandSequence;
            return submit(new DevelopCommand(SimulationIdentity.Command(sequence, seat.ForceId), seat.ForceId, sequence, development));
        }
        foreach (var work in WorkOrder)
        {
            if (!policy.WorkRules.TryGetValue(work, out var rule) || !rule.AvailableTo(corps.IsRoot, barbarian: false))
            {
                reports.Add(new(corps.Id, work, rule is { Enabled: false } ? AiWorkEnd.Disabled : AiWorkEnd.Permission, 0, 0));
                continue;
            }
            if (!AiWorkGate.Calendar(world.Clock, world.Simulation.Started, force.SchedulingKey, rule, advanced))
            {
                reports.Add(new(corps.Id, work, AiWorkEnd.Calendar, 0, 0));
                continue;
            }
            long revision = engine.Revision;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            int limit = AiWorkGate.Attempts(rule, advanced);
            var activity = work switch
            {
                AiWork.Train => DomesticActivity.Train,
                AiWork.Repair => DomesticActivity.Repair,
                AiWork.Commerce => DomesticActivity.Commerce,
                AiWork.Cultivation => DomesticActivity.Cultivation,
                AiWork.Patrol => DomesticActivity.Patrol,
                _ => throw new InvalidOperationException("Unsupported player automatic domestic work."),
            };
            var report = DomesticWork.Run(activity, limit, projection.Domestic, () => random.Next(100), Develop)
                .ToReport(corps.Id, work);
            reports.Add(report with
            {
                InputRevision = revision,
                ElapsedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started,
                AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated,
            });
        }
    }

    private static AiWorkReport SearchLocal(SimulationEngine engine, CorpsState corps, ControlSeat seat,
        Func<GameCommand, bool> submit)
    {
        var world = engine.Snapshot;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var places = world.Settlements.Where(s => s.OwnerId == seat.ForceId &&
            corps.Includes(s.CorpsId)).Select(s => s.Id).ToHashSet();
        var abilities = engine.GetAbilities(world);
        int minimumPolitics = engine.Companion.PlayerAutoSearchMinimumPolitics;
        var actors = world.Officers.Where(p => !p.IsDormant && p.IsServing && !p.Acted &&
            p.OwnerId == seat.ForceId && p.UnitId is null && p.SettlementId is int home && places.Contains(home) &&
            abilities[p.Id].Politics >= minimumPolitics)
            .OrderBy(p => p.Id).Select(p => p.Id).ToArray();
        int attempted = 0, submitted = 0, rejected = 0;
        foreach (int id in actors)
        {
            if (engine.Boundary != SimulationBoundary.Stable) break;
            if (engine.GetOfficer(id)?.SettlementId is not int home ||
                !engine.GetPersonnelJourney(seat.ForceId, id, home, PersonnelJourneyKind.Search, includeAdvice: false).Available) continue;
            long sequence = engine.NextCommandSequence;
            attempted++;
            if (submit(new SearchCommand(SimulationIdentity.Command(sequence, seat.ForceId), seat.ForceId, sequence, [id], home))) submitted++;
            else rejected++;
        }
        return new(corps.Id, AiWork.Search, actors.Length == 0 ? AiWorkEnd.NoActors : AiWorkEnd.Completed, attempted, submitted)
        {
            Rejected = rejected, InputRevision = world.Revision,
            ElapsedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started,
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated,
        };
    }
}
