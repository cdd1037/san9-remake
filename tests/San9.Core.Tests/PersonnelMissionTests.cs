using San9.Tests;
using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class PersonnelMissionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InvalidBatchSearchDoesNotReserveAnyMember(int invalid)
    {
        var engine = Engine(World());
        ImmutableArray<int> ids = invalid switch { 0 => default, 1 => [], 2 => [11,11], 3 => [11,999], _ => [11,20] };
        var before = engine.Snapshot;
        var command = new SearchCommand(Guid.NewGuid(),1,0,ids,1);
        Assert.NotEqual(CommandRejection.None,engine.GetPreparationEligibility(new("player"),command));
        var result = engine.Execute(new("player"),command);
        Assert.False(result.Submission.Accepted);
        Assert.Empty(result.Events.OfType<TaskStartedEvent>());
        StateAssert.Equal(before,engine.Snapshot);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InvalidBatchRecruitmentDoesNotReserveAnyMember(int invalid)
    {
        var engine = Engine(World());
        ImmutableArray<int> ids = invalid switch { 0 => default, 1 => [], 2 => [11,11], 3 => [11,999], _ => [11,20] };
        var before = engine.Snapshot;
        var command = new RecruitOfficersCommand(Guid.NewGuid(),1,0,ids,20);
        Assert.NotEqual(CommandRejection.None,engine.GetPreparationEligibility(new("player"),command));
        var result = engine.Execute(new("player"),command);
        Assert.False(result.Submission.Accepted);
        Assert.Empty(result.Events);
        StateAssert.Equal(before,engine.Snapshot);
    }

    [Fact]
    public void BatchRecruitmentOrdersIndependentTasksAndCancelsRemainingAttemptsAfterSuccess()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[11] with { BaseAbilities = new(50,50,500,50) });
        world.Commit(mutation);
        var engine = Engine(world);
        var reordered = Engine(WorldState.Restore(engine.CaptureStableState()));
        var command = new RecruitOfficersCommand(Guid.NewGuid(),1,0,[12,11],20);
        var result = engine.Execute(new("player"),command);
        Assert.True(result.Submission.Accepted);
        EventAssert.Equal(result.Events,reordered.Execute(new("player"),command with { OfficerIds = [11,12] }).Events);
        StateAssert.Equal(engine.Snapshot,reordered.Snapshot);
        var tasks = result.Events.OfType<TaskStartedEvent>().Select(e => e.Task).ToArray();
        Assert.Equal(new[] { 11,12 },tasks.Select(t => t.OfficerId));
        Assert.Equal(2,tasks.Select(t => t.Id).Distinct().Count());
        foreach (var task in tasks)
        {
            var single = Engine(World());
            Assert.True(single.Execute(new("player"),command with { OfficerIds = [task.OfficerId] }).Submission.Accepted);
            Assert.Equal(Assert.Single(single.Snapshot.Simulation.Tasks).Journey!.SuccessRoll,task.Journey!.SuccessRoll);
        }
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        List<DomainEvent> outcomes = [];
        for (int i = 0; i < 2; i++)
        {
            var events = Advance(engine);
            EventAssert.Equal(events,Advance(restored));
            outcomes.AddRange(events);
        }
        Assert.True(Assert.Single(outcomes.OfType<RecruitmentResolvedEvent>()).Success);
        Assert.Contains(outcomes.OfType<TaskCancelledEvent>(),e => e.TaskId == tasks[1].Id);
        Assert.DoesNotContain(outcomes.OfType<OfficerLoyaltyChangedEvent>(),e => e.Reason.StartsWith("recruit-failure"));
        Assert.All(engine.Snapshot.Simulation.Tasks,t => Assert.Equal("personnel-return",t.Kind));
        Assert.Contains(engine.Snapshot.Simulation.Tasks,t => t.OfficerId == 12);
        Assert.False(engine.Snapshot.Officers.Single(p => p.Id == 12).Acted);
        Assert.False(engine.GetPersonnelJourney(1,12,1,PersonnelJourneyKind.Search).Available);
        EventAssert.Equal(Advance(engine),Advance(restored));
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        StateAssert.Equal(engine.Snapshot,restored.Snapshot);
    }

    [Fact]
    public void BatchRecruitmentResolvesLaterAttemptAgainstEarlierFailureFeedback()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[11] with { BaseAbilities = new(50,50,0,50) });
        mutation.Replace(mutation.Officers[12] with { BaseAbilities = new(50,50,500,50) });
        mutation.Replace(mutation.Officers[20].WithLoyalty(1,50));
        world.Commit(mutation);
        var engine = Engine(world);
        Assert.True(engine.Execute(new("player"),new RecruitOfficersCommand(Guid.NewGuid(),1,0,[12,11],20)).Submission.Accepted);
        List<DomainEvent> events = [.. Advance(engine), .. Advance(engine)];
        var results = events.OfType<RecruitmentResolvedEvent>().ToArray();
        Assert.Equal(new[] { 11,12 },results.Select(e => e.OfficerId));
        Assert.False(results[0].Success);
        Assert.True(results[1].Success);
        Assert.Contains(events.OfType<ForceRelationChangedEvent>(),e => e.Current < e.Previous);
        Assert.Equal(1,engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
    }

    [Fact]
    public void BatchSearchOrdersIndependentTasksAndPublishesFinalDepartureCommanderThenRestoresReturns()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[1] with { IsCommander = true });
        world.Commit(mutation);
        var engine = Engine(world);
        var reordered = Engine(WorldState.Restore(engine.CaptureStableState()));
        var command = new SearchCommand(Guid.NewGuid(),1,0,[12,1,11],1);
        var result = engine.Execute(new("player"),command);
        Assert.True(result.Submission.Accepted);
        var other = reordered.Execute(new("player"),command with { OfficerIds = [11,12,1] });
        EventAssert.Equal(result.Events,other.Events);
        StateAssert.Equal(engine.Snapshot,reordered.Snapshot);
        Assert.Null(Assert.Single(result.Events.OfType<CommanderChangedEvent>(), e => e.PlaceId == 1).OfficerId);
        var tasks = result.Events.OfType<TaskStartedEvent>().Select(e => e.Task).ToArray();
        Assert.Equal(new[] { 1,11,12 },tasks.Select(t => t.OfficerId));
        Assert.Equal(3,tasks.Select(t => t.Id).Distinct().Count());
        Assert.All(tasks,t => Assert.Equal(command.Sequence,t.Sequence));
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        var completed = Advance(engine);
        EventAssert.Equal(completed,Advance(restored));
        Assert.Equal(3,completed.OfType<SearchResolvedEvent>().Count());
        Assert.Equal(3,completed.OfType<PersonnelReturnedEvent>().Count());
        Assert.All(completed.OfType<PersonnelReturnedEvent>(), e => Assert.False(e.Arrival.Notify));
        var batch = Assert.Single(completed.OfType<PersonnelReturnGroupEvent>());
        Assert.Equal(new GameClock(190, 1, 11), batch.Clock);
        Assert.Equal(1, batch.OfficerIds[0]);
        Assert.Equal([1, 11, 12], batch.OfficerIds.Order());
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        Assert.True(engine.Snapshot.Officers.Single(p => p.Id == 1).IsCommander);
        StateAssert.Equal(engine.Snapshot,restored.Snapshot);
    }

    [Fact]
    public void PreparationEligibilityMatchesTrialsAndRefreshesAfterPersonnelLeaves()
    {
        var engine = Engine(World());
        GameCommand[] commands = [new RecruitOfficersCommand(Guid.NewGuid(), 1, 0, [11], 20),
            new SearchCommand(Guid.NewGuid(), 1, 0, [11], 30),
            new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [11], 1)];
        var before = engine.Snapshot;
        foreach (var context in new[] { new CommandContext("player"), new CommandContext("forged") })
        foreach (var command in commands)
            Assert.Equal(engine.Validate(context, command).Rejection, engine.GetPreparationEligibility(context, command));
        StateAssert.Equal(before, engine.Snapshot);
        Assert.True(engine.Execute(new("player"), commands[0]).Submission.Accepted);
        foreach (var command in commands.Select(c => c with { CommandId = Guid.NewGuid(), Sequence = engine.Snapshot.Simulation.NextSequence }))
        {
            Assert.Equal(engine.Validate(new("player"), command).Rejection, engine.GetPreparationEligibility(new("player"), command));
            Assert.NotEqual(CommandRejection.None, engine.GetPreparationEligibility(new("player"), command));
        }
    }

    [Fact]
    public void AccurateRecruitAdviceUsesTheSubmittedRollAndLiveThresholdWithoutMutatingWorld()
    {
        var world = World(); var mutation = world.BeginMutation();
        mutation.Replace(mutation.Forces[1] with { AdviserId = 12 });
        mutation.Replace(mutation.Officers[12] with { Status = OfficerStatus.Strategist });
        world.Commit(mutation); var engine = Engine(world);
        var before = engine.Snapshot;
        var preview = engine.GetPersonnelJourney(1,11,20,PersonnelJourneyKind.Recruit);
        for (int i = 0; i < 30; i++) Assert.Equal(preview,engine.GetPersonnelJourney(1,11,20,PersonnelJourneyKind.Recruit));
        StateAssert.Equal(before, engine.Snapshot);
        Assert.True(preview.Available);
        Assert.Equal(engine.GetRecruitmentThreshold(11, 20), preview.RecruitmentThreshold);
        Assert.Equal(15,preview.Days);
        Assert.True(Recruit(engine).Submission.Accepted);
        RecruitmentResolvedEvent? outcome = null;
        for (int i = 0; i < 3 && outcome is null; i++) outcome = Advance(engine).OfType<RecruitmentResolvedEvent>().SingleOrDefault();
        Assert.NotNull(outcome);
        Assert.Equal(outcome.Success,preview.Advice.Opinion == AdviserOpinion.Favorable);
        Assert.Equal(outcome.Roll < outcome.Threshold,outcome.Success);
    }
    [Fact]
    public void SearchPreviewRejectsUnavailableActorsAndIncludesTheDiscoveryGate()
    {
        var world = World(); var mutation = world.BeginMutation();
        mutation.Replace(mutation.Forces[1] with { AdviserId = 12 });
        mutation.Replace(mutation.Officers[12] with { Status = OfficerStatus.Strategist });
        mutation.Replace(mutation.Officers[11] with { BaseAbilities = new(50,50,100,200) });
        world.Commit(mutation); var engine = Engine(world);
        Assert.Contains(30,engine.GetSearchPlaces(1));
        Assert.DoesNotContain(2,engine.GetSearchPlaces(1));
        Assert.Equal(AdviserOpinion.Favorable,engine.GetPersonnelJourney(1,11,30,PersonnelJourneyKind.Search).Advice.Opinion);
        Assert.Equal(AdviserOpinion.Unfavorable,engine.GetPersonnelJourney(1,11,1,PersonnelJourneyKind.Search).Advice.Opinion);
        Assert.Equal(AdviserOpinion.NoAdviser,Engine(World()).GetPersonnelJourney(1,11,1,PersonnelJourneyKind.Search).Advice.Opinion);
        Assert.True(engine.Execute(new("player"),new SearchCommand(Guid.NewGuid(),1,0,[11],30)).Submission.Accepted);
        Assert.False(engine.GetPersonnelJourney(1,11,30,PersonnelJourneyKind.Search).Available);
    }
    [Theory]
    [InlineData(OfficerStatus.Serving)]
    [InlineData(OfficerStatus.Captive)]
    public void BarbarianAffiliationRejectsRecruitmentWithoutChangingState(OfficerStatus status)
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Forces[2] with { IsBarbarian = true });
        mutation.Replace(mutation.Officers[20].WithLoyalty(1, 200).WithLoyalty(2, 0) with
            { Status = status, SettlementId = status == OfficerStatus.Captive ? 1 : 2 });
        world.Commit(mutation);
        var engine = Engine(world);
        var before = engine.Snapshot;

        Assert.False(Recruit(engine).Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
    }

    [Fact]
    public void TargetJoiningBarbarianForceCancelsPendingRecruitmentAndReturnsActor()
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        Guid taskId = Assert.Single(engine.Snapshot.Simulation.Tasks).Id;
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Forces[2] with { IsBarbarian = true });
        world.Commit(mutation);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));

        var events = Advance(engine);
        Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
        Assert.Single(events.OfType<TaskCancelledEvent>(), e => e.TaskId == taskId);
        Assert.DoesNotContain(events, e => e is RecruitmentResolvedEvent);
        Assert.Equal(2, engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
        for (int xun = 0; xun < 5 && engine.Snapshot.Simulation.Tasks.Length > 0; xun++)
            Assert.Equal(CanonicalJson.Text(Advance(engine)), CanonicalJson.Text(Advance(restored)));
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        Assert.Equal(1, engine.Snapshot.Officers.Single(p => p.Id == 11).SettlementId);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
    }

    [Fact]
    public void PendingSearchKeepsDiscoveryRollWhileRunSeedCanChangeCandidateAndRestoreRepeatsResult()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[11] with { BaseAbilities = new(50, 50, 100, 200) });
        mutation.Replace(mutation.Officers[20] with
        {
            OwnerId = null, Status = OfficerStatus.Undiscovered, SettlementId = null, RegionId = 30
        });
        world.Commit(mutation);
        var original = Engine(world);
        Assert.True(original.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [11], 30)).Submission.Accepted);
        var pending = original.CaptureStableState();
        var task = Assert.Single(pending.Simulation.Tasks);
        HashSet<int> discovered = [];
        for (ulong runSeed = 0; runSeed < 16; runSeed++)
        {
            var state = pending with { Simulation = pending.Simulation with { RunSeed = runSeed, RandomStreams = [] } };
            var run = Engine(WorldState.Restore(state));
            var restored = Engine(WorldState.Restore(state));
            Assert.Equal(task, Assert.Single(run.Snapshot.Simulation.Tasks));
            var events = Advance(run);
            Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
            StateAssert.Equal(run.Snapshot, restored.Snapshot);
            var search = Assert.Single(events.OfType<SearchResolvedEvent>());
            Assert.NotNull(search.DiscoveredOfficerId);
            discovered.Add(search.DiscoveredOfficerId.Value);
        }
        Assert.Equal(new[] { 20, 21 }, discovered.Order().ToArray());
    }

    [Theory]
    [InlineData(false, 0UL)]
    [InlineData(false, 190UL)]
    [InlineData(true, 0UL)]
    [InlineData(true, 190UL)]
    public void SubmissionRollIgnoresRunSeedCommandIdAndOtherSubmissionOrder(bool search, ulong seed)
    {
        var direct = Engine(World(seed));
        var origin = direct.CaptureStableState();
        var loaded = Engine(WorldState.Restore(origin with
        {
            Simulation = origin.Simulation with { RunSeed = seed + 123, RandomStreams = [] }
        }));
        void Submit(SimulationEngine engine, int actor)
        {
            GameCommand command = search
                ? new SearchCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, [actor], 30)
                : new RecruitOfficersCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, [actor], 20);
            Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        }
        Submit(direct, 11);
        Submit(loaded, 12);
        Submit(loaded, 11);
        var expected = Assert.Single(direct.Snapshot.Simulation.Tasks).Journey!.SuccessRoll;
        Assert.Equal(expected, loaded.Snapshot.Simulation.Tasks.Single(t => t.OfficerId == 11).Journey!.SuccessRoll);
        Assert.Empty(loaded.Snapshot.Simulation.RandomStreams);
        Assert.Equal(origin.Simulation.RandomStreams, direct.Snapshot.Simulation.RandomStreams);
        var restored = Engine(WorldState.Restore(loaded.CaptureStableState()));
        Assert.Equal(expected, restored.Snapshot.Simulation.Tasks.Single(t => t.OfficerId == 11).Journey!.SuccessRoll);
    }

    [Fact]
    public void DelegatedRecruitmentUsesPlayerCaptiveRulesForAdviceAndResolution()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.AddCorps(new(3, 1, 13, new(1000, 1000)));
        mutation.Replace(mutation.Settlements[3] with { CorpsId = 3 });
        mutation.Replace(mutation.Officers[13] with { Status = OfficerStatus.Governor });
        mutation.Replace(mutation.Forces[1] with { AdviserId = 12 });
        mutation.Replace(mutation.Officers[12] with { Status = OfficerStatus.Strategist });
        mutation.Replace(mutation.Officers[20].WithLoyalty(1, 255).WithLoyalty(2, 176) with
            { Status = OfficerStatus.Captive, SettlementId = 3, Affinity = 50 });
        world.Commit(mutation);
        var engine = Engine(world);
        Assert.True(engine.GetRecruitmentThreshold(13, 20) >= 100);
        engine.ConfigureCompanion(new() { HarderPlayerCaptiveRecruitment = true });
        var preview = engine.GetPersonnelJourney(1, 13, 20, PersonnelJourneyKind.Recruit);
        Assert.Equal(0, preview.RecruitmentThreshold);
        Assert.Equal(AdviserOpinion.Unfavorable, preview.Advice.Opinion);
        Assert.Equal(preview.Advice, engine.GetPersonnelAdvice(1, PersonnelJourneyKind.Recruit, [(13, 20)])[(13, 20)].Advice);
        Assert.True(engine.Execute(new(CorpsControl.ControllerId(3)),
            new RecruitOfficersCommand(Guid.NewGuid(), 1, 0, [13], 20)).Submission.Accepted);
        var result = Assert.Single(Advance(engine).OfType<RecruitmentResolvedEvent>());
        Assert.Equal(preview.RecruitmentThreshold, result.Threshold);
        Assert.False(result.Success);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void CaptiveRecruitmentRequiresOwnDetentionAndCanRecruitAboveOriginalLoyalty100(int detention, bool accepted)
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[20].WithLoyalty(1, 200).WithLoyalty(2, 120) with
            { Status = OfficerStatus.Captive, SettlementId = detention });
        world.Commit(mutation);
        var engine = Engine(world);
        var before = engine.Snapshot;
        Assert.Equal(accepted, Recruit(engine).Submission.Accepted);
        if (!accepted) { StateAssert.Equal(before, engine.Snapshot); return; }
        var events = Advance(engine);
        Assert.True(Assert.Single(events.OfType<RecruitmentResolvedEvent>()).Success);
        Assert.Equal(1, engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
        Assert.Equal(OfficerStatus.Serving, engine.Snapshot.Officers.Single(p => p.Id == 20).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidTargetCancelsOnceAndReturnsToCurrentOrReplacementHome(bool loseSource)
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        Guid original = Assert.Single(engine.Snapshot.Simulation.Tasks).Id;
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[20] with { OwnerId = null, Status = OfficerStatus.Undiscovered, SettlementId = null, RegionId = 30 });
        if (loseSource) mutation.Replace(mutation.Settlements[1] with { Durability = 0 });
        world.Commit(mutation);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        var events = Advance(engine);
        Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
        Assert.Single(events.OfType<TaskCancelledEvent>(), e => e.TaskId == original);
        Assert.DoesNotContain(events, e => e is RecruitmentResolvedEvent);
        Assert.Equal(loseSource ? 3 : 1, engine.Snapshot.Officers.Single(p => p.Id == 11).SettlementId);
        for (int xun = 0; xun < 5 && engine.Snapshot.Simulation.Tasks.Length > 0; xun++)
            Assert.Equal(CanonicalJson.Text(Advance(engine)), CanonicalJson.Text(Advance(restored)));
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void RecruitingSearchingOfficerPreservesIdentityAndCleansTheirMission(bool local, bool searchingBeforeOrder)
    {
        var world = World();
        var engine = Engine(world);
        Guid searchId = Guid.NewGuid();
        void Search()
        {
            var mutation = world.BeginMutation();
            var command = new SearchCommand(searchId, 2, mutation.Simulation.NextSequence, [20], local ? 2 : 30);
            Assert.Equal(CommandRejection.None, PersonnelMissions.StartSearch(mutation, new("ai:2"), command, Places, null, []));
            mutation.SetSimulation(mutation.Simulation with { NextSequence = mutation.Simulation.NextSequence + 1 });
            world.Commit(mutation);
        }
        if (searchingBeforeOrder) Search();
        Assert.Contains(20, engine.GetRecruitTargets(1, 11));
        Assert.True(Recruit(engine).Submission.Accepted);
        var recruitment = engine.Snapshot.Simulation.Tasks.Single(t => t.OfficerId == 11);
        if (!searchingBeforeOrder) Search();
        var events = new List<DomainEvent>();
        for (int xun = 0; xun < 2; xun++)
            events.AddRange(Advance(engine));
        Assert.DoesNotContain(events.OfType<TaskCancelledEvent>(), e => e.TaskId == recruitment.Id);
        Assert.True(Assert.Single(events.OfType<RecruitmentResolvedEvent>()).Success);
        Assert.Equal(1, engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
        Assert.DoesNotContain(engine.Snapshot.Simulation.Tasks, t => t.Id == searchId);
        Assert.Single(engine.Snapshot.Simulation.Tasks, t => t.OfficerId == 20 && t.Kind == "personnel-return");
        if (!local) Assert.Single(events.OfType<TaskCancelledEvent>(), e => e.TaskId == searchId && e.Reason == "person-affiliation-changed");
    }

    [Fact]
    public void TargetMoveCompletionPreservesIncomingRecruitmentAndAlienation()
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        Assert.True(engine.Execute(new("player"), new AlienateCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, 12, 20)).Submission.Accepted);
        var incoming = engine.Snapshot.Simulation.Tasks.Select(t => t.Id).ToArray();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Settlements[3] with { OwnerId = 2, CorpsId = 2 });
        var moving = new PersistentTask(Guid.NewGuid(), "personnel-move", "ai:2", 2, 20, 2,
            mutation.Clock, mutation.Clock, 0, mutation.Simulation.NextSequence)
            { Journey = new(3, null, null) { Route = new(Places.Places[2].Position, Places.Places[3].Position, false) } };
        List<DomainEvent> events = [];
        PersonnelTransitions.Move(mutation, moving, events, Places, true);
        // Losing the submitted destination after the person moves must not invalidate either mission.
        var previous = mutation.Settlements[2];
        mutation.Replace(previous with { IsDestroyed = true, Durability = 0 });
        SettlementTasks.LocationChanged(mutation, previous, "settlement-destroyed", new() { Personnel = Places }, events);
        Assert.All(incoming, id => Assert.Contains(mutation.Simulation.Tasks, t => t.Id == id));
        Assert.Empty(events.OfType<TaskCancelledEvent>());
        var rule = new SimulationRules { Personnel = Places }.FindTask("personnel-recruit")!;
        Assert.True(rule.Validate(mutation, mutation.Simulation.Tasks.Single(t => t.OfficerId == 11)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovedRecruitmentTargetSetsReturnOriginBeforeAffiliationChanges(bool success)
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        var task = Assert.Single(engine.Snapshot.Simulation.Tasks);
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Settlements[3] with { OwnerId = 2, CorpsId = 2 });
        mutation.Replace(mutation.Officers[13] with { SettlementId = 1 });
        mutation.Replace(mutation.Officers[2] with { SettlementId = 3 });
        mutation.Replace(mutation.Officers[20].WithLoyalty(1, success ? 110 : 0) with { SettlementId = 3 });
        mutation.MaintainLeadership([]);
        world.Commit(mutation);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        List<DomainEvent> events = [];
        for (int xun = 0; xun < 2; xun++)
        {
            var next = Advance(engine);
            EventAssert.Equal(next, Advance(restored));
            events.AddRange(next);
        }
        var resolved = Assert.Single(events.OfType<RecruitmentResolvedEvent>());
        Assert.Equal(task.Due, resolved.Clock);
        Assert.Equal(success, resolved.Success);
        var returning = Assert.Single(events.OfType<TaskStartedEvent>(), e => e.Task.Kind == PersonnelReturns.Kind && e.Task.OfficerId == 11).Task;
        Assert.Equal(Places.Places[3].Position, returning.Journey!.Route.Origin);
        Assert.Equal(3, returning.Journey.ReturnLeg!.OriginPlaceId);
        Assert.Equal(1, returning.Journey.ReturnLeg.CountdownDays);
        Assert.Equal(resolved.Clock.NextDay(), returning.Due);
        Assert.Equal(success ? 1 : 2, engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
        Assert.Equal(success ? 1 : 3, engine.Snapshot.Officers.Single(p => p.Id == 20).SettlementId);
        if (success)
        {
            var recruitReturn = Assert.Single(events.OfType<TaskStartedEvent>(), e => e.Task.Kind == PersonnelReturns.Kind && e.Task.OfficerId == 20).Task;
            Assert.Equal(Places.Places[3].Position, recruitReturn.Journey!.Route.Origin);
        }
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
    }

    private static readonly PersonnelRulebook Places = new([new(1, MapCoordinates.Center(new(0, 0))), new(2, MapCoordinates.Center(new(90, 0))), new(3, MapCoordinates.Center(new(0, 1))), new(30, MapCoordinates.Center(new(30, 30)))]);
    private static WorldState World(ulong seed = 190) => WorldState.Create(new(190, 1, 1), seed,
        [new(1, 1000) { LeaderId = 1, BaseTrust = 1000 }, new(2, 0) { LeaderId = 2 }],
        [new(1, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100), new(2, 2, 0, 100, 100, 0, 0, 0, 100, 0, 100),
         new(3, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100)],
        [new(1, 1, 1, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler },
         new(2, 2, 2, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler, Affinity = 50 },
         new(11, 1, 1, new(50, 50, 100, 50), false), new(12, 1, 1, new(50, 50, 100, 50), false),
         new(13, 1, 3, new(50, 50, 100, 50), false),
         new(20, 2, 2, new(50, 50, 50, 50), false) { ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 110).Add(2, 90), Righteousness = 5 },
         new(21, null, null, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered, RegionId = 30, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 0) }],
        relations: [new(1, 2, 80)], controls: [new("player", 1, ControllerKind.Player)], cityIndependenceEnabled: false, corps: [new San9.Core.Domain.CorpsState(1, 1, 1, new(10000, 10000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, 2, new(10000, 10000)) { IsRoot = true }]);
    private static SimulationEngine Engine(WorldState world) => new(world, EconomyRulebook.Empty, Places);
    private static CommandOutcome Recruit(SimulationEngine engine, int actor = 11, int target = 20) =>
        engine.Execute(new("player"), new RecruitOfficersCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, [actor], target));
    private static IReadOnlyList<DomainEvent> Advance(SimulationEngine engine, bool acceptSearchRecruitment = true)
    {
        engine.EndControl(new("player"));
        List<DomainEvent> events = [.. engine.AdvanceXun().Events];
        while (engine.GetSearchRecruitmentPrompt() is { } prompt)
        {
            var response = new RespondDailyTaskCommand(SimulationEngineTests.Id(100000 + (int)engine.Snapshot.Simulation.NextSequence),
                prompt.ForceId, engine.Snapshot.Simulation.NextSequence, prompt.TaskId, prompt.Step, acceptSearchRecruitment);
            var result = engine.Execute(new("player"), response);
            Assert.True(result.Submission.Accepted);
            events.AddRange(result.Events);
        }
        return events;
    }

    [Fact]
    public void RecruitmentWaitsAndRestoresSubmissionRollThenChangesAffiliation()
    {
        var engine = Engine(World());
        Assert.True(Recruit(engine).Submission.Accepted);
        var task = Assert.Single(engine.Snapshot.Simulation.Tasks);
        Assert.Equal(new GameClock(190, 1, 15), task.Due);
        Assert.Equal(1, task.OriginSettlementId);
        Assert.Equal(2, task.Journey!.DestinationPlaceId);
        Advance(engine);
        Assert.Equal(2, engine.Snapshot.Officers.Single(p => p.Id == 20).OwnerId);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        Assert.Equal(task.Journey.SuccessRoll, Assert.Single(restored.Snapshot.Simulation.Tasks).Journey!.SuccessRoll);
        var events = Advance(engine);
        Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        Assert.True(Assert.Single(events.OfType<RecruitmentResolvedEvent>()).Success);
        var target = restored.Snapshot.Officers.Single(p => p.Id == 20);
        Assert.Equal(1, target.OwnerId);
        Assert.Equal(1, target.SettlementId);
        Assert.Equal(45, target.LoyaltyTo(2));
        Assert.Equal(100, target.LoyaltyTo(1));
        Assert.Equal(2, restored.Snapshot.Simulation.Tasks.Count(t => t.Kind == "personnel-return"));
        Assert.Equal(CanonicalJson.Text(Advance(engine)), CanonicalJson.Text(Advance(restored)));
        Assert.Empty(restored.Snapshot.Simulation.Tasks);
    }

    [Fact]
    public void ArrivalRecomputesThresholdAndFailureKeepsAffiliation()
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        var change = world.BeginMutation();
        change.Replace(change.Officers[20].WithLoyalty(2, 100));
        world.Commit(change);
        Advance(engine);
        var events = Advance(engine);
        var result = Assert.Single(events.OfType<RecruitmentResolvedEvent>());
        Assert.False(result.Success);
        Assert.Equal(0, result.Threshold);
        var target = engine.Snapshot.Officers.Single(p => p.Id == 20);
        Assert.Equal(2, target.OwnerId);
        Assert.Equal(2, target.SettlementId);
        Assert.Equal(100, target.LoyaltyTo(2));
        Assert.DoesNotContain(events, e => e is OfficerAbilityGrownEvent);
        Assert.DoesNotContain(engine.Snapshot.Simulation.RandomStreams, r => r.Name == "personnel-politics-growth");
    }

    [Fact]
    public void RecruitingAnAdviserClearsTheOldForceReference()
    {
        var world = World();
        var change = world.BeginMutation();
        change.Replace(change.Officers[20] with { Status = OfficerStatus.Strategist });
        change.Replace(change.Forces[2] with { AdviserId = 20 });
        world.Commit(change);
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        Advance(engine);
        Advance(engine);
        Assert.Null(engine.Snapshot.Forces.Single(f => f.Id == 2).AdviserId);
        Assert.Equal(OfficerStatus.Serving, engine.Snapshot.Officers.Single(p => p.Id == 20).Status);
        StateAssert.Equal(engine.Snapshot, Engine(WorldState.Restore(engine.Snapshot)).Snapshot);
    }

    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, 0)]
    public void NonHostingOrDestroyedDestinationsRejectAllMoveParticipants(bool canHost, int durability)
    {
        var world = World();
        var change = world.BeginMutation();
        change.Replace(change.Settlements[3] with { CanHostPersons = canHost, Durability = durability });
        world.Commit(change);
        var engine = Engine(world);
        var before = engine.Snapshot;
        var result = engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [11, 12], 3));
        Assert.False(result.Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
    }

    [Fact]
    public void FirstRecruitmentCancelsCompetingRecruitmentExactlyOnce()
    {
        var engine = Engine(World());
        Assert.True(Recruit(engine, 11).Submission.Accepted);
        Assert.True(Recruit(engine, 12).Submission.Accepted);
        Advance(engine);
        var events = Advance(engine);
        Assert.Single(events.OfType<RecruitmentResolvedEvent>());
        Assert.Single(events.OfType<TaskCompletedEvent>());
        Assert.Single(events.OfType<TaskCancelledEvent>());
        Assert.Equal(12, Assert.Single(events.OfType<PersonnelJourneyInterruptedEvent>()).OfficerId);
        Assert.Equal(3, engine.Snapshot.Simulation.Tasks.Count(t => t.Kind == "personnel-return"));
        Advance(engine);
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
    }

    [Fact]
    public void MultiOriginMoveIsAtomicAndUsesOneTaskPerOfficer()
    {
        var engine = Engine(World());
        var result = engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [13, 11], 1));
        Assert.False(result.Submission.Accepted); // One participant is already at the destination.
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        var world = WorldState.Restore(engine.Snapshot);
        var change = world.BeginMutation();
        change.Replace(change.Settlements[2] with { OwnerId = 1 });
        change.Replace(change.Officers[2] with { SettlementId = 1, OwnerId = 1 });
        change.Replace(change.Forces[2] with { LeaderId = null }); change.Replace(ResourceAccounts.Root(change, 2) with { LeaderId = null });
        change.Replace(change.Officers[20] with { SettlementId = 1, OwnerId = 1 });
        world.Commit(change);
        engine = Engine(world);
        Assert.True(engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [13, 11], 2)).Submission.Accepted);
        Assert.All(engine.Snapshot.Officers.Where(p => p.Id is 11 or 13), p => Assert.Equal(2, p.SettlementId));
        Assert.False(engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, [11], 3)).Submission.Accepted);
        StateAssert.Equal(engine.Snapshot, Engine(WorldState.Restore(engine.Snapshot)).Snapshot);
        Assert.Equal(2, engine.Snapshot.Simulation.Tasks.Count());
        Assert.Single(engine.Snapshot.Simulation.Tasks.Select(t => t.Sequence).Distinct());
        Assert.Equal(new[] { 1, 3 }, engine.Snapshot.Simulation.Tasks.Select(t => t.OriginSettlementId));
        Advance(engine);
        var restored = Engine(WorldState.Restore(engine.Snapshot));
        var events = Advance(restored);
        Assert.Equal(2, events.OfType<OfficerMovedEvent>().Count());
        Assert.All(restored.Snapshot.Officers.Where(p => p.Id is 11 or 13), p => Assert.Equal(2, p.SettlementId));
    }

    [Fact]
    public void DestinationLossCancelsMovementAndAffiliationChangeCancelsTravel()
    {
        var world = World();
        var engine = Engine(world);
        Assert.True(engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [11], 3)).Submission.Accepted);
        var change = world.BeginMutation();
        change.Replace(change.Officers[13] with { SettlementId = 1 });
        change.Replace(change.Settlements[3] with { OwnerId = 2 });
        world.Commit(change);
        Assert.Single(Advance(engine).OfType<TaskCancelledEvent>());
        Assert.Equal(1, engine.Snapshot.Officers.Single(p => p.Id == 11).SettlementId);
        Assert.True(Recruit(engine).Submission.Accepted);
        change = world.BeginMutation();
        List<DomainEvent> events = [];
        PersonnelTransitions.Recruit(change, 11, 2, 2, events, Places, false);
        world.Commit(change);
        Assert.Single(events.OfType<TaskCancelledEvent>());
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
        Assert.Equal(2, engine.Snapshot.Officers.Single(p => p.Id == 11).OwnerId);
    }

    [Fact]
    public void SearchDiscoversOnlyAtDestinationAndCanBeFollowedByRecruitment()
    {
        var observer = new DiscoveryObserver { Personnel = Places };
        var engine = new SimulationEngine(World(), observer);
        bool found = false;
        for (int attempt = 0; attempt < 10 && !found; attempt++)
        {
            Assert.True(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1,
                engine.Snapshot.Simulation.NextSequence, [11], 30)).Submission.Accepted);
            var events = Advance(engine);
            found = Assert.Single(events.OfType<SearchResolvedEvent>()).DiscoveredOfficerId == 21;
            while (engine.Snapshot.Simulation.Tasks.Any(t => t.OfficerId == 11)) Advance(engine);
        }
        Assert.True(found);
        var target = engine.Snapshot.Officers.Single(p => p.Id == 21);
        Assert.Equal(OfficerStatus.Free, target.Status);
        Assert.Null(target.OwnerId);
        Assert.Null(target.SettlementId);
        Assert.Equal(30, target.RegionId);
        Assert.Equal(49, target.LoyaltyTo(1));
        Assert.Equal(190, target.StatusStartYear);
        Assert.True(observer.DiscoveredWithActionConsumed);
        for (int attempt = 0; attempt < 10 && engine.Snapshot.Officers.Single(p => p.Id == 21).OwnerId is null; attempt++)
        {
            Assert.True(Recruit(engine, target: 21).Submission.Accepted);
            Advance(engine);
            Advance(engine);
        }
        target = engine.Snapshot.Officers.Single(p => p.Id == 21);
        Assert.Equal(1, target.OwnerId);
        Assert.Null(target.RegionId);
        Assert.Equal(1, target.SettlementId);
    }

    private sealed class DiscoveryObserver : SimulationRules
    {
        internal bool DiscoveredWithActionConsumed { get; private set; }
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage == ResolutionStage.UnitAndBuildingEvents && world.Officers[21].Status == OfficerStatus.Free)
                DiscoveredWithActionConsumed |= world.Officers[21].Acted;
        }
    }

    [Fact]
    public void AppointmentAndRewardPreserveJourneyThroughRestore()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[11].WithLoyalty(1, 80) with { BaseAbilities = new(50, 80, 100, 50) });
        world.Commit(mutation);
        var engine = Engine(world);
        Assert.True(engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [11], 3)).Submission.Accepted);
        var journey = Assert.Single(engine.Snapshot.Simulation.Tasks);
        Assert.True(engine.Execute(new("player"), new AppointAdviserCommand(Guid.NewGuid(), 1, 1, 11)).Submission.Accepted);
        Assert.True(engine.Execute(new("player"), new RewardOfficerCommand(Guid.NewGuid(), 1, 2, 11)).Submission.Accepted);
        Assert.Equal(journey, Assert.Single(engine.Snapshot.Simulation.Tasks));
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        int loyaltyBefore = restored.Snapshot.Officers.Single(p => p.Id == 11).Loyalty;
        var continuedEvents = Advance(engine);
        EventAssert.Equal(continuedEvents, Advance(restored));
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        var person = restored.Snapshot.Officers.Single(p => p.Id == 11);
        Assert.Equal(OfficerStatus.Strategist, person.Status);
        Assert.Equal(3, person.SettlementId);
        Assert.Equal(loyaltyBefore + continuedEvents.OfType<OfficerLoyaltyChangedEvent>()
            .Where(e => e.OfficerId == 11 && e.ForceId == 1 && e.Reason is "paid-salary" or "unpaid-salary")
            .Sum(e => e.Current - e.Previous), person.Loyalty);
        Assert.Empty(restored.Snapshot.Simulation.Tasks);
        Assert.True(restored.Execute(new("player"), new RewardOfficerCommand(Guid.NewGuid(), 1,
            restored.Snapshot.Simulation.NextSequence, 11)).Submission.Accepted);
        Assert.Equal(Math.Min(100, person.Loyalty + 10), restored.Snapshot.Officers.Single(p => p.Id == 11).Loyalty);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("search")]
    [InlineData("recruit")]
    public void RewardDuringPersonnelJourneyPreservesTaskAndPreventsDuplicates(string kind)
    {
        var engine = Engine(World());
        Guid id = Guid.NewGuid();
        GameCommand journey = kind switch
        {
            "move" => new MoveOfficersCommand(id, 1, 0, [11], 3),
            "search" => new SearchCommand(id, 1, 0, [11], 30),
            _ => new RecruitOfficersCommand(id, 1, 0, [11], 20)
        };
        Assert.True(engine.Execute(new("player"), journey).Submission.Accepted);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        foreach (var current in new[] { engine, restored })
        {
            var before = current.Snapshot;
            var reward = new RewardOfficerCommand(Guid.NewGuid(), 1, current.Snapshot.Simulation.NextSequence, 11);
            Assert.True(current.Execute(new("player"), reward).Submission.Accepted);
            Assert.Equal(Assert.Single(before.Simulation.Tasks), Assert.Single(current.Snapshot.Simulation.Tasks));
            var again = new RewardOfficerCommand(Guid.NewGuid(), 1, current.Snapshot.Simulation.NextSequence, 11);
            Assert.Equal(CommandRejection.AlreadyRewarded, current.Execute(new("player"), again).Submission.Rejection);
        }
    }

    [Fact]
    public void InvalidMovementAndBusyRecruitmentDoNotConsumeRandomOrSequence()
    {
        var engine = Engine(World());
        var before = engine.Snapshot;
        var unavailable = engine.Execute(new("player"), new MoveOfficersCommand(Guid.NewGuid(), 1, 0, [11], 30));
        Assert.False(unavailable.Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        Assert.True(Recruit(engine).Submission.Accepted);
        before = engine.Snapshot;
        Assert.False(Recruit(engine).Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
    }

    [Fact]
    public void SearchIncreasesLoyaltyBeforeTestingImmediateRecruitment()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[21].WithLoyalty(1, 40));
        world.Commit(mutation);
        var engine = Engine(world);
        List<DomainEvent> events = [];
        for (int attempt = 0; attempt < 10 && engine.Snapshot.Officers.Single(p => p.Id == 21).OwnerId is null; attempt++)
        {
            Assert.True(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1,
                engine.Snapshot.Simulation.NextSequence, [11], 30)).Submission.Accepted);
            events.AddRange(Advance(engine));
            events.AddRange(Advance(engine));
        }
        Assert.Equal(1, engine.Snapshot.Officers.Single(p => p.Id == 21).OwnerId);
        Assert.Contains(events, e => e is OfficerLoyaltyChangedEvent { Previous: 40, Current: 60 });
        Assert.Contains(events, e => e is SearchResolvedEvent { Recruited: true });
    }

    [Fact]
    public void DestroyedOriginRejectsSearchAndRecruitmentWithoutChangingState()
    {
        var world = World();
        var engine = Engine(world);
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Settlements[1] with { Durability = 0 });
        world.Commit(mutation);
        var before = engine.Snapshot;
        Assert.False(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [11], 1)).Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
        Assert.False(Recruit(engine).Submission.Accepted);
        StateAssert.Equal(before, engine.Snapshot);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(30, 0)]
    [InlineData(30, 30)]
    [InlineData(30, 300)]
    public void SearchReturnsBeforeNextOrdersOnlyWhenReturnDistanceIsZero(int destination, int distance)
    {
        var places = new PersonnelRulebook([new(1, new(0, 0)), new(2, new(900, 0)),
            new(3, new(30, 0)), new(30, new(distance, 0))], new Dictionary<int, int> { [30] = 1 });
        var engine = new SimulationEngine(World(), EconomyRulebook.Empty, places);
        Assert.True(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [1], destination)).Submission.Accepted);
        var restored = new SimulationEngine(WorldState.Restore(engine.CaptureStableState()), EconomyRulebook.Empty, places);
        var events = Advance(engine);
        Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        Assert.Equal(new GameClock(190, 1, 11), Assert.Single(events.OfType<SearchResolvedEvent>()).Clock);
        Assert.Equal(new GameClock(190, 1, 11), engine.Snapshot.Clock);
        Assert.False(engine.Snapshot.Officers.Single(p => p.Id == 1).Acted);
        if (distance == 0)
        {
            Assert.Empty(engine.Snapshot.Simulation.Tasks);
            var arrival = Assert.Single(events.OfType<PersonnelReturnedEvent>());
            Assert.Equal(new GameClock(190, 1, 11), arrival.Clock);
            int map = events.ToList().FindIndex(e => e is StageCompletedEvent
                { Clock: { Day: 10 }, Stage: ResolutionStage.DailyCombat });
            int units = events.ToList().FindIndex(e => e is StageCompletedEvent
                { Clock: { Day: 11 }, Stage: ResolutionStage.UnitAndBuildingEvents });
            Assert.True(map >= 0 && map < events.ToList().IndexOf(arrival) && events.ToList().IndexOf(arrival) < units);
            Assert.True(engine.Snapshot.Officers.Single(p => p.Id == 1).IsCommander);
        }
        else
        {
            Assert.Single(engine.Snapshot.Simulation.Tasks);
            Assert.Empty(events.OfType<PersonnelReturnedEvent>());
        }
        Assert.Equal(distance == 0, engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 1, [1], 1)).Submission.Accepted);
    }

    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData(null, 1, true, true)]
    [InlineData(null, 2, true, false)]
    [InlineData(1, 2, true, true)]
    [InlineData(2, 1, true, false)]
    [InlineData(null, null, false, true)]
    [InlineData(null, 1, false, true)]
    [InlineData(null, 2, false, false)]
    public void SearchTargetsUseTheirOwnerThenTheUnownedRegionsParentCity(int? targetOwner, int? cityOwner, bool built, bool accepted)
    {
        var world = WorldState.Create(new(190, 1, 1), 190,
            [new(1, 0) { LeaderId = 1 }, new(2, 0) { LeaderId = 2 }],
            [new(1, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100), new(2, 2, 0, 100, 100, 0, 0, 0, 100, 0, 100),
             new(3, cityOwner, 0, 100, 100, 0, 0, 0, 100, 0, 100),
             .. built ? new[] { new SettlementState(30, targetOwner, 0, 100, 100, 0, 0, 0, 100, 0, 100)
                 { Kind = SettlementKind.Facility } } : []],
            [new(1, 1, 1, new(50, 50, 1, 50), false) { Status = OfficerStatus.Ruler },
             new(2, 2, 2, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler }],
            controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 1, new(10000, 10000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, 2, new(10000, 10000)) { IsRoot = true }]);
        var places = new PersonnelRulebook(Places.Places.Values, new Dictionary<int, int> { [30] = 3 });
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, places);
        var before = engine.Snapshot;
        Assert.Equal(accepted, engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [1], 30)).Submission.Accepted);
        if (!accepted) StateAssert.Equal(before, engine.Snapshot);
    }

    [Fact]
    public void SearchRechecksParentCityOwnershipBeforeResolving()
    {
        var world = World();
        var places = new PersonnelRulebook(Places.Places.Values, new Dictionary<int, int> { [30] = 3 });
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, places);
        Assert.True(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [11], 30)).Submission.Accepted);
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[13] with { SettlementId = 1 });
        mutation.Replace(mutation.Settlements[3] with { OwnerId = 2 });
        world.Commit(mutation);
        var events = Advance(engine);
        Assert.Single(events.OfType<TaskCancelledEvent>());
        Assert.Empty(events.OfType<SearchResolvedEvent>());
        Assert.Equal(OfficerStatus.Undiscovered, engine.Snapshot.Officers.Single(p => p.Id == 21).Status);
    }

    [Fact]
    public void ZeroDistanceRecruitmentRestoresAndResolvesAtFirstDailyCommandStage()
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[20] with { OwnerId = null, Status = OfficerStatus.Free, SettlementId = 1 });
        world.Commit(mutation);
        var engine = Engine(world);
        Assert.True(Recruit(engine).Submission.Accepted);
        var task = Assert.Single(engine.Snapshot.Simulation.Tasks);
        Assert.Equal(task.Started, task.Due);
        var restored = Engine(WorldState.Restore(engine.CaptureStableState()));
        var events = Advance(engine);
        Assert.Equal(CanonicalJson.Text(events), CanonicalJson.Text(Advance(restored)));
        Assert.Equal(task.Started, Assert.Single(events.OfType<RecruitmentResolvedEvent>()).Clock);
        Assert.All(events.OfType<PersonnelReturnedEvent>(), e => Assert.Equal(task.Started.NextDay(), e.Clock));
        Assert.Empty(engine.Snapshot.Simulation.Tasks);
    }

    [Theory]
    [InlineData(PersonnelJourneyKind.Recruit, 0, 1)]
    [InlineData(PersonnelJourneyKind.Recruit, 30, 1)]
    [InlineData(PersonnelJourneyKind.Recruit, 300, 10)]
    [InlineData(PersonnelJourneyKind.Recruit, 301, 11)]
    [InlineData(PersonnelJourneyKind.Move, 30, 1)]
    [InlineData(PersonnelJourneyKind.Move, 300, 10)]
    [InlineData(PersonnelJourneyKind.Search, 0, 10)]
    [InlineData(PersonnelJourneyKind.Search, 301, 20)]
    public void CountdownIncludesDispatchDayAndResolvesInItsCommandPhase(PersonnelJourneyKind kind, int distance, int expectedDay)
    {
        var world = World();
        var mutation = world.BeginMutation();
        mutation.Replace(mutation.Officers[20] with { OwnerId = null, Status = OfficerStatus.Free, SettlementId = null, RegionId = 30 });
        world.Commit(mutation);
        var places = new PersonnelRulebook([new(1, new(0, 0)), new(2, new(900, 0)), new(3, new(distance, 0)), new(30, new(distance, 0))]);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, places);
        var id = Guid.NewGuid();
        GameCommand command = kind switch
        {
            PersonnelJourneyKind.Recruit => new RecruitOfficersCommand(id, 1, 0, [11], 20),
            PersonnelJourneyKind.Move => new MoveOfficersCommand(id, 1, 0, [11], 3),
            _ => new SearchCommand(id, 1, 0, [11], 30)
        };
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var lastDay = new GameClock(190, 1, expectedDay);
        bool closing = kind == PersonnelJourneyKind.Search;
        var due = closing ? lastDay.NextDay() : lastDay;
        Assert.Equal(due, Assert.Single(engine.Snapshot.Simulation.Tasks).Due);
        List<DomainEvent> events = [];
        for (int xun = 0; xun < (expectedDay + 9) / 10; xun++)
        {
            var restored = new SimulationEngine(WorldState.Restore(engine.CaptureStableState()), EconomyRulebook.Empty, places);
            var current = Advance(engine);
            Assert.Equal(CanonicalJson.Text(current), CanonicalJson.Text(Advance(restored)));
            StateAssert.Equal(engine.Snapshot, restored.Snapshot);
            events.AddRange(current);
            if (expectedDay > (xun + 1) * 10)
            {
                Assert.Single(engine.Snapshot.Simulation.Tasks);
                Assert.Empty(events.OfType<TaskCompletedEvent>());
                Assert.False(engine.Snapshot.Officers.Single(p => p.Id == 11).Acted);
                Assert.False(engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 1, [11], 30)).Submission.Accepted);
            }
        }
        var completed = Assert.Single(events.OfType<TaskCompletedEvent>(), e => e.TaskId == id);
        Assert.Equal(due, completed.Clock);
        int completion = events.IndexOf(completed);
        int before = events.FindIndex(e => e is StageCompletedEvent s && s.Clock == lastDay && s.Stage == ResolutionStage.BeforeDailyCommands);
        int after = events.FindIndex(e => e is StageCompletedEvent s && s.Clock == due &&
            s.Stage == (closing ? ResolutionStage.UnitAndBuildingEvents : ResolutionStage.DailyCommands));
        Assert.True(before >= 0 && before < completion && completion < after);
        Assert.DoesNotContain(engine.Snapshot.Simulation.Tasks, t => t.Id == id);
    }
}
