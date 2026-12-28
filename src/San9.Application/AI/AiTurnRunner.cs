using System.Collections.Immutable;
using San9.Application.AI.Domestic;
using San9.Application.AI.Military;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class AiTurnRunner
{
    internal static AiState Run(SimulationEngine engine, ScenarioSessionDefinition definition, ControlSeat seat,
        AiState state, List<DomainEvent> events, List<AiWorkReport> reports, TurnPlanningContext planning)
    {
        var cursor = state.Continuation;
        if (cursor is null)
        {
            state = StrategyPlanner.PrepareGlobal(engine.Snapshot, state,
                state.Campaigns.IsEmpty || state.PreparedClock == engine.Clock ? null : planning.Get(engine.Snapshot));
            PlayerDomesticAutomation.Run(engine, definition, seat, state, events, reports);
            cursor = new(seat, engine.Snapshot.Corps.Where(c => c.OwnerId == seat.ForceId)
                .OrderByDescending(c => c.IsRoot).Select(c => c.Id).ToImmutableArray(), 0, false, 0,
                ImmutableDictionary<int, long>.Empty, null);
        }
        else if (cursor.Seat != seat) throw new InvalidOperationException("AI continuation belongs to another control.");
        var force = engine.Snapshot.Forces.Single(f => f.Id == seat.ForceId);
        var simulation = engine.Snapshot.Simulation;
        bool advanced = simulation.NewGame.Difficulty == GameDifficulty.Advanced;
        while (!cursor.Queue.IsEmpty && engine.Boundary == SimulationBoundary.Stable)
        {
            int selected = cursor.Queue[0];
            var corps = engine.Snapshot.Corps.FirstOrDefault(c => c.Id == selected);
            if (corps is null || seat.Kind == ControllerKind.Player && corps.IsRoot && engine.Companion.PlayerCorpsAutomation != PlayerCorpsAutomationMode.Full)
            {
                cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Prepared = false, WorkIndex = 0 };
                continue;
            }
            var geography = planning.Get(engine.Snapshot);
            var context = new CommandContext(CorpsControl.ControllerId(corps.Id));
            var stream = new StableRandom(cursor.Prepared ? cursor.RandomState : StableRandom.DeriveSeed(simulation.RunSeed,
                FormattableString.Invariant($"original-ai:{corps.Id}:{engine.Clock.DayNumber}")));
            var random = new AiRandom(stream);
            var strategy = cursor.Prepared ? state.Corps.Single(c => c.CorpsId == corps.Id) :
                StrategyPlanner.PrepareCorps(engine.Snapshot, corps, state, geography, random);
            if (!cursor.Prepared)
            {
                state = state with { Corps = state.Corps.Where(c => c.CorpsId != corps.Id).Append(strategy).OrderBy(c => c.CorpsId).ToImmutableArray() };
                cursor = cursor with
                {
                    Prepared = true, Quotas = Staffing.Quotas(engine.Snapshot, corps.Id, geography), AbandonedTargets = [],
                    RemainingTransfers = 0
                };
            }
            var forceState = state.Forces.Single(f => f.ForceId == seat.ForceId);
            var policy = state.Policy;
            var options = AiPermissions.CorpsOptions(engine.Snapshot, engine.Companion, seat.ForceId);
            bool recruitment = policy.WorkRules[AiWork.Recruit].AvailableTo(corps.IsRoot, force.IsBarbarian) &&
                CorpsSchedule.Allows(corps, AiWork.Recruit, options.DomesticDelegationRecruitment);
            var domestic = new DomesticProjection(engine, definition.Content, corps.Id, geography, recruitment);
            bool needsTrade = false;
            bool TradeFirst()
            {
                if (!Gate(AiWork.Trade).Open) return false;
                var account = domestic.Budget();
                return needsTrade = account.Food.Balance < account.RationDemand || account.Money < account.SalaryDemand;
            }
            DomesticInputs Capture() => domestic.Domestic();
            bool Submitted(CommandOutcome result)
            {
                if (result.Submission.Accepted)
                {
                    events.AddRange(result.Events);
                    AutomaticResponseRunner.Run(engine, events);
                }
                return result.Submission.Accepted;
            }
            bool Submit(GameCommand command) => Submitted(engine.Execute(context, command));
            (Guid Id, long Sequence) Identity()
            {
                long sequence = engine.NextCommandSequence;
                return (SimulationIdentity.Command(sequence, seat.ForceId), sequence);
            }
            bool Develop(DevelopmentCommand development)
            {
                var id = Identity();
                return Submit(new DevelopCommand(id.Id, seat.ForceId, id.Sequence, development));
            }
            var personnel = new PersonnelPlanner(engine, definition, corps.Id, geography, context, random, Submit);
            MilitaryPlanner? militaryWork = null;
            var content = definition.Content with { AiPolicy = policy };
            // Permission applies to the action. Calendar and attempts belong to the scheduled work.
            AiWorkEnd? Restriction(AiWork task)
            {
                if (!policy.WorkRules.TryGetValue(task, out var rule)) return AiWorkEnd.PreparationFailed;
                if (!rule.Enabled) return AiWorkEnd.Disabled;
                if (!rule.AvailableTo(corps.IsRoot, force.IsBarbarian) ||
                    !CorpsSchedule.Allows(corps, task, options.DomesticDelegationRecruitment) ||
                    !AiPermissions.Allows(engine.Snapshot, engine.Companion, seat.ForceId, task))
                    return AiWorkEnd.Permission;
                return null;
            }
            WorkWindow Gate(AiWork task)
            {
                // These are standing duties of the root corps, independent of the scenario calendar.
                if (task is AiWork.Adviser or AiWork.Offices or AiWork.Reward)
                    return corps.IsRoot && !force.IsBarbarian ? new(null, 1) : new(AiWorkEnd.Permission);
                if (Restriction(task) is { } denied) return new(denied);
                var rule = policy.WorkRules[task];
                bool scheduled = AiWorkGate.Calendar(engine.Clock, simulation.Started, forceState.SchedulingKey, rule, advanced);
                // A pending departure does not open a general attack window.
                if (!scheduled && (task != AiWork.Attack || !state.Campaigns.Any(c => c.CorpsId == corps.Id && !c.Pending.IsEmpty)))
                    return new(AiWorkEnd.Calendar);
                return new(null, AiWorkGate.Attempts(rule, advanced), PendingOnly: !scheduled);
            }
            int workIndex = -1;
            bool pairedRequest = false;
            foreach (var work in CorpsSchedule.Order(corps.IsRoot, force.IsBarbarian, TradeFirst))
            {
                workIndex++;
                if (workIndex < cursor.WorkIndex || pairedRequest && work == AiWork.FulfillRequest) continue;
                if (!ReferenceEquals(geography, planning.Get(engine.Snapshot)))
                {
                    geography = planning.Get(engine.Snapshot);
                    domestic = new(engine, definition.Content, corps.Id, geography, recruitment);
                    personnel = new(engine, definition, corps.Id, geography, context, random, Submit);
                    cursor = cursor with { Quotas = Staffing.Quotas(engine.Snapshot, corps.Id, geography) };
                }
                long revision = engine.Revision;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                void Report(AiWorkReport report) => reports.Add(report with { InputRevision = revision,
                    ElapsedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started,
                    AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated });
                var window = Gate(work);
                if (window.Denied is { } blocked)
                {
                    Report(new(corps.Id, work, blocked, 0, 0));
                    continue;
                }
                int limit = window.Attempts;
                if (militaryWork is null && (work == AiWork.MoveOfficers || needsTrade && work == AiWork.Trade ||
                    MilitaryPlanner.Handles(work)) &&
                    definition.MilitaryRules is { } military)
                    militaryWork = new MilitaryPlanner(engine, content, military, definition.Rules,
                        planning, corps.Id, context, random, (command, prepared) => Submitted(prepared is null
                            ? engine.Execute(context, command) : engine.Execute(context, (DeployUnitCommand)command, prepared)),
                        domestic) { AbandonedTargets = cursor.AbandonedTargets, RequestAllocation = cursor.RequestAllocation };
                if (work <= AiWork.Train)
                {
                    var activity = work switch
                    {
                        AiWork.Patrol => DomesticActivity.Patrol,
                        AiWork.Commerce => DomesticActivity.Commerce,
                        AiWork.Cultivation => DomesticActivity.Cultivation,
                        AiWork.Repair => DomesticActivity.Repair,
                        AiWork.Recruit => DomesticActivity.Recruit,
                        AiWork.Train => DomesticActivity.Train,
                        _ => throw new InvalidOperationException("Unsupported domestic work."),
                    };
                    var result = DomesticWork.Run(activity, limit, Capture, () => random.Next(100), Develop,
                        new(corps.Id, state.Campaigns, militaryWork?.Defenses, engine.Snapshot.Units));
                    Report(result.ToReport(corps.Id, work));
                }
                else if (work == AiWork.Trade)
                {
                    var protectedPeople = needsTrade ? militaryWork?.TradeReserve(state, strategy,
                        Gate(AiWork.Attack), Gate(AiWork.FulfillRequest).Open) : null;
                    Report(EconomyPlanner.Trade(corps.Id, limit, Capture, () => engine.Snapshot,
                        (place, people, direction) => engine.GetFoodTradeQuote(seat.ForceId, place, people, direction),
                        (place, people, plan) =>
                        {
                            var id = Identity();
                            return Submit(new FoodTradeCommand(id.Id, seat.ForceId, id.Sequence, place, people, plan.Direction, plan.FoodAmount));
                        }, protectedPeople));
                }
                else if (work == AiWork.Residual)
                {
                    var training = Restriction(AiWork.Train);
                    var search = Restriction(AiWork.Search);
                    if (training is { } blockedTraining && (force.IsBarbarian || search is not null))
                    {
                        Report(new(corps.Id, work, blockedTraining, 0, 0));
                        continue;
                    }
                    bool SearchLocal(int person, int place)
                    {
                        var id = Identity();
                        return Submit(new SearchCommand(id.Id, seat.ForceId, id.Sequence, [person], place));
                    }
                    Report(EconomyPlanner.Residual(corps.Id, force.IsBarbarian, limit, Capture, () => engine.Snapshot,
                        training is null ? Develop : null, search is null ? SearchLocal : null, domestic.Observe));
                }
                else if (work == AiWork.CreateCorps)
                {
                    int firstEvent = events.Count;
                    var organization = Staffing.Organize(engine, definition.Content, corps.Id, geography, Submit);
                    Report(organization);
                    if (organization.Submitted > 0)
                    {
                        foreach (var change in events.Skip(firstEvent))
                        {
                            if (change is CorpsDissolvedEvent dissolved && dissolved.ForceId == seat.ForceId)
                                cursor = cursor with { Queue = cursor.Queue.Remove(dissolved.CorpsId) };
                            if (change is CorpsCreatedEvent created && created.ForceId == seat.ForceId)
                                cursor = cursor with { Queue = cursor.Queue.Add(created.CorpsId) };
                        }
                        cursor = cursor with { Quotas = Staffing.Quotas(engine.Snapshot, corps.Id, geography) };
                        state = state.Reconcile(engine.Snapshot);
                    }
                }
                else if (PersonnelPlanner.Handles(work))
                {
                    var result = personnel.Run(work, limit, state, cursor.Quotas, militaryWork);
                    Report(result);
                    if (work == AiWork.MoveOfficers)
                        cursor = cursor with { RemainingTransfers = limit - result.Attempts };
                }
                else if (StrategyActions.Handles(work))
                    Report(new StrategyActions(engine, content, definition.MilitaryRules, definition.Rules.Governance,
                        corps.Id, context, random, planning.TerrainRoutes, Submit, geography).Run(work, limit, state, strategy));
                else if (MilitaryPlanner.Handles(work))
                {
                    int requestAttempts = work == AiWork.Attack && !force.IsBarbarian ? Gate(AiWork.FulfillRequest).Attempts : 0;
                    Report(militaryWork?.Run(work, limit, state, strategy, window.PendingOnly, requestAttempts) ??
                        new(corps.Id, work, AiWorkEnd.PreparationFailed, 0, 0));
                    if (militaryWork?.PairedReport is { } paired)
                    {
                        // Both quotas share the same input and planning cost. Count that cost once.
                        reports.Add(paired with { InputRevision = revision });
                        pairedRequest = true;
                    }
                    if (militaryWork is not null && militaryWork.RequestAllocation != cursor.RequestAllocation)
                        cursor = cursor with { RequestAllocation = militaryWork.RequestAllocation };
                    if (work is AiWork.Attack or AiWork.Retreat && militaryWork is not null && !force.IsBarbarian)
                        state = state.WithCampaigns(corps.Id, militaryWork.Campaigns);
                    // Only a permitted, already executed movement work can have attempts left.
                    if (cursor.RemainingTransfers > 0 && militaryWork?.EmptiedFacilities is { } emptied &&
                        engine.Boundary == SimulationBoundary.Stable)
                    {
                        revision = engine.Revision;
                        started = System.Diagnostics.Stopwatch.GetTimestamp();
                        allocated = GC.GetAllocatedBytesForCurrentThread();
                        var moves = personnel.Run(AiWork.MoveOfficers, cursor.RemainingTransfers, state,
                            cursor.Quotas, militaryWork, emptied);
                        if (moves.Attempts > 0) Report(moves);
                        cursor = cursor with { RemainingTransfers = cursor.RemainingTransfers - moves.Attempts };
                    }
                }
                else if (work == AiWork.DisposePrisoner)
                {
                    var progress = personnel.Dispose(cursor.Prisoners ?? personnel.PreparePrisoners(), limit);
                    if (engine.Boundary == SimulationBoundary.AwaitingDecision)
                        return state with { Continuation = cursor with
                        {
                            WorkIndex = workIndex, RandomState = stream.State, Prisoners = progress,
                            AbandonedTargets = militaryWork?.AbandonedTargets ?? cursor.AbandonedTargets
                        } };
                    Report(new(corps.Id, work, progress.Attempts >= limit ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.Completed,
                        progress.Attempts, progress.Submitted) { Rejected = progress.Rejected, EmptyPlans = progress.EmptyPlans });
                    cursor = cursor with { Prisoners = null };
                }
                else throw new InvalidOperationException($"No production executor for AI work {work}.");
                if (engine.Boundary == SimulationBoundary.Terminal) return state with { Continuation = null };
            }
            cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Prepared = false, WorkIndex = 0 };
        }
        return state with { Continuation = null };
    }
}
