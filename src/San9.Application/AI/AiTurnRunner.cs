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
    internal static readonly ImmutableArray<AiWork> RootFirst = [AiWork.Offices, AiWork.CreateCorps,
        AiWork.Retreat, AiWork.Deploy, AiWork.Gift, AiWork.Surrender, AiWork.Trade,
        AiWork.RecruitLocal, AiWork.ReturnPrisoner, AiWork.MoveOfficers, AiWork.Adviser,
        AiWork.ConfiscateTreasure, AiWork.DisposePrisoner, AiWork.GrantTreasure, AiWork.Reward, AiWork.RequestAttack];
    internal static readonly ImmutableArray<AiWork> ChildFirst = [AiWork.Retreat, AiWork.Deploy,
        AiWork.Trade, AiWork.RecruitLocal, AiWork.MoveOfficers];
    internal static readonly ImmutableArray<AiWork> BarbarianFirst = [AiWork.Retreat, AiWork.Deploy,
        AiWork.Attack, AiWork.FulfillRequest, AiWork.Train, AiWork.Recruit, AiWork.Repair, AiWork.Gift];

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
                .OrderByDescending(c => c.IsRoot).Select(c => c.Id).ToImmutableArray(), [], 0, false, 0,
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
                cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Seen = cursor.Seen.Add(selected), Prepared = false, WorkIndex = 0 };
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
            var secondary = force.IsBarbarian ? ImmutableArray<AiWork>.Empty : policy.SecondaryBatches[strategy.Mode];
            if (!force.IsBarbarian && corps.Delegation is DomesticDelegation &&
                AiPermissions.CorpsOptions(engine.Snapshot, engine.Companion, seat.ForceId).DomesticDelegationRecruitment &&
                !secondary.Contains(AiWork.Recruit))
            {
                int training = secondary.IndexOf(AiWork.Train);
                secondary = secondary.Insert(training >= 0 ? training : 0, AiWork.Recruit);
            }
            var works = (force.IsBarbarian ? BarbarianFirst : corps.IsRoot ? RootFirst : ChildFirst)
                .Concat(secondary).Append(AiWork.Residual).ToArray();
            var domestic = new DomesticProjection(engine, definition.Content, corps.Id, geography, policy.RecruitmentEnabled);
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
            var personnel = new PersonnelPlanner(engine, definition.Content, corps.Id, geography, context, random, Submit);
            MilitaryPlanner? militaryWork = null;
            var content = definition.Content with { AiPolicy = policy };
            for (int workIndex = cursor.WorkIndex; workIndex < works.Length; workIndex++)
            {
                if (!ReferenceEquals(geography, planning.Get(engine.Snapshot)))
                {
                    geography = planning.Get(engine.Snapshot);
                    domestic = new(engine, definition.Content, corps.Id, geography, policy.RecruitmentEnabled);
                    personnel = new(engine, definition.Content, corps.Id, geography, context, random, Submit);
                    cursor = cursor with { Quotas = Staffing.Quotas(engine.Snapshot, corps.Id, geography) };
                }
                var work = works[workIndex];
                long revision = engine.Revision;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                void Report(AiWorkReport report) => reports.Add(report with { InputRevision = revision,
                    ElapsedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started,
                    AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated });
                if (!policy.WorkRules.TryGetValue(work, out var rule))
                {
                    Report(new(corps.Id, work, AiWorkEnd.PreparationFailed, 0, 0));
                    continue;
                }
                rule = AiWorkGate.EffectiveRule(work, rule);
                if (force.IsBarbarian && !rule.AllowsBarbarians || !corps.IsRoot && !rule.AllowsChildCorps ||
                    !AiPermissions.Allows(engine.Snapshot, engine.Companion, seat.ForceId, work))
                {
                    Report(new(corps.Id, work, AiWorkEnd.Permission, 0, 0));
                    continue;
                }
                bool unrestrictedRewardTiming = seat.Kind == ControllerKind.Automatic && work == AiWork.Reward &&
                    engine.Companion.DisableComputerRewardTimingRestrictions;
                bool outsideCalendar = !unrestrictedRewardTiming &&
                    !AiWorkGate.Calendar(engine.Clock, simulation.Started, forceState.SchedulingKey, rule, advanced);
                // A scheduled departure belongs to an existing attack. It must not
                // open another general attack window for the rest of the corps.
                if (outsideCalendar && (work != AiWork.Attack || !state.Campaigns.Any(c =>
                    c.CorpsId == corps.Id && !c.Pending.IsEmpty)))
                {
                    Report(new(corps.Id, work, AiWorkEnd.Calendar, 0, 0));
                    continue;
                }
                int limit = AiWorkGate.Attempts(rule, advanced, forceState.Group);
                if (militaryWork is null && (work == AiWork.MoveOfficers || MilitaryPlanner.Handles(work)) &&
                    definition.MilitaryRules is { } military)
                    militaryWork = new MilitaryPlanner(engine, content, military, definition.Rules,
                        planning, corps.Id, context, random, (command, prepared) => Submitted(prepared is null
                            ? engine.Execute(context, command) : engine.Execute(context, (DeployUnitCommand)command, prepared)),
                        domestic) { AbandonedTargets = cursor.AbandonedTargets };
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
                    Report(EconomyPlanner.Trade(corps.Id, limit, Capture, () => engine.Snapshot,
                        (place, people, direction) => engine.GetFoodTradeQuote(seat.ForceId, place, people, direction),
                        (place, people, plan) =>
                        {
                            var id = Identity();
                            return Submit(new FoodTradeCommand(id.Id, seat.ForceId, id.Sequence, place, people, plan.Direction, plan.FoodAmount));
                        }));
                else if (work == AiWork.Residual)
                    Report(EconomyPlanner.Residual(corps.Id, force.IsBarbarian, limit, Capture, () => engine.Snapshot, Develop,
                        (person, place) =>
                        {
                            var id = Identity();
                            return Submit(new SearchCommand(id.Id, seat.ForceId, id.Sequence, [person], place));
                        }, domestic.Observe));
                else if (work == AiWork.CreateCorps)
                {
                    int firstEvent = events.Count;
                    var organization = Staffing.Organize(engine, definition.Content, corps.Id, geography, Submit);
                    Report(organization);
                    if (organization.Submitted > 0)
                    {
                        // The allocator may immediately reuse the highest dissolved id. Replay membership changes in order.
                        foreach (var change in events.Skip(firstEvent))
                        {
                            if (change is CorpsDissolvedEvent dissolved && dissolved.ForceId == seat.ForceId)
                            {
                                int id = dissolved.CorpsId;
                                cursor = cursor with { Queue = cursor.Queue.Remove(id), Seen = cursor.Seen.Remove(id) };
                                state = state with
                                {
                                    Corps = state.Corps.RemoveAll(c => c.CorpsId == id),
                                    Campaigns = state.Campaigns.RemoveAll(c => c.CorpsId == id),
                                };
                            }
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
                    Report(militaryWork?.Run(work, limit, state, strategy, outsideCalendar) ??
                        new(corps.Id, work, AiWorkEnd.PreparationFailed, 0, 0));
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
                    Report(new(corps.Id, work, progress.Attempts >= limit ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.NoCandidates,
                        progress.Attempts, progress.Submitted) { Rejected = progress.Rejected, EmptyPlans = progress.EmptyPlans });
                    cursor = cursor with { Prisoners = null };
                }
                else throw new InvalidOperationException($"No production executor for AI work {work}.");
                if (engine.Boundary == SimulationBoundary.Terminal) return state with { Continuation = null };
            }
            cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Seen = cursor.Seen.Add(corps.Id), Prepared = false, WorkIndex = 0 };
        }
        return state with { Continuation = null };
    }
}
