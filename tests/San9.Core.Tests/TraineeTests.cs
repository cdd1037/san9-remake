using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed partial class TraineeTests
{
    internal static TraineeRules Training(int offset = 0)
    {
        var book = new TraineeCatalog([new("陈", 1), new("陶", 2)], ["文", "平", "平"], ["月", "清"],
            [new("face-m", PortraitGender.Male), new("face-f", PortraitGender.Female)],
            Enumerable.Range(offset, 31).ToImmutableArray());
        return new(book, Enumerable.Range(0, 31).Select(i => new TacticRule(i + offset, i < 15 ? i / 3 : 5 + (i - 15) / 4,
            TacticEffect.Martial, 10, 9, 300, true, false, [])), new Dictionary<int, string> { [11] = "陈平", [50] = "赵九" });
    }

    private static readonly SimulationRules Rules = new()
    {
        Personnel = new([new(1, new(2, 2)), new(2, new(12, 2)), new(3, new(22, 2))]) { Training = Training() }
    };

    private static WorldState World(ulong seed = 47, bool twoPlayers = false)
    {
        static SettlementState City(int id, int owner) => new(id, owner, 100, 100, 100, 50, 100, 100, 100, 100, 100)
            { Kind = SettlementKind.City, ConsumesFood = false };
        return WorldState.Create(new(190, 2, 1), seed,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 21 }],
            [City(1, 1), City(2, 2), City(3, 1)],
            [new(11, 1, 1, new(92, 98, 80, 86), false) { Status = OfficerStatus.Ruler, Affinity = 20, LearnedTactics = [0, 12, 16] },
             new(12, 1, 1, new(35, 46, 55, 50), false) { Personality = 1, Affinity = 90, LearnedTactics = [1, 2, 5] },
             new(13, 1, 3, new(100, 70, 97, 89), false) { Personality = 3, LearnedTactics = [3, 6, 9, 29] },
             new(21, 2, 2, new(79, 60, 60, 99), false) { Status = OfficerStatus.Ruler },
             new(22, 2, 2, new(60, 60, 60, 60), false)],
            controls: [new("player", 1, ControllerKind.Player),
                twoPlayers ? new("player", 2, ControllerKind.Player) : new("ai", 2, ControllerKind.Automatic)],
            corps: [new(1, 1, 11, new(5000, 50000)) { IsRoot = true }, new(2, 2, 21, new(5000, 50000)) { IsRoot = true }],
            naturalDeathsEnabled: false, annualAppearancesEnabled: false, officeRequestsEnabled: false,
            forceEmergenceEnabled: false, freeOfficerMigrationEnabled: false, cityIndependenceEnabled: false,
            forceConsolidationEnabled: false);
    }

    private static WorldMutation Entry(int remaining = 9, ulong seed = 47, OfficerAbilityRules? abilities = null)
    {
        var world = World(seed).BeginMutation(abilities);
        world.SetClock(new(190, 3, 1));
        world.SetSimulation(world.Simulation with { Boundary = SimulationBoundary.Stable });
        Set(world, new()
        {
            ForceId = 1, DiscovererId = 11, Trigger = 3, Identity = new("陈", "文", "face-m", 1, false, 175),
            Stage = TraineeStage.Training, MentorId = 12, Remaining = remaining, Evaluation = 1,
            Abilities = new(48, 49, 50, 51), Initial = new(48, 49, 50, 51), Caps = new(98, 99, 95, 91),
            Righteousness = 5, Affinity = 25, Personality = 3, LifespanTier = 5
        });
        return world;
    }
    private static void Set(WorldMutation world, TraineeState student) => world.SetSimulation(world.Simulation with
        { Trainees = world.Simulation.Trainees.SetItem(student.ForceId, student) });
    private static TraineeState Student(WorldMutation world) => world.Simulation.Trainees[1];
    private static AdvanceXunResult Next(SimulationEngine engine)
    {
        foreach (var seat in engine.Snapshot.Simulation.Controls.Skip(engine.Snapshot.Simulation.ActiveControl))
            engine.EndControl(new(seat.ControllerId));
        return engine.AdvanceXun();
    }

    [Fact]
    public void CaptureThenReplacementIsIsolatedFromNormalPeopleAndOtherRandomStreams()
    {
        var world = World().BeginMutation();
        PersonnelTransitions.Capture(world, 22, 1, null, Rules.Personnel, []);
        var first = Student(world);
        Assert.Equal(3, first.Trigger);
        Assert.Equal(11, first.DiscovererId);
        Assert.Equal(TraineeStage.Waiting, first.Stage);
        Assert.NotEqual("陈平", first.Identity.Name);
        Assert.True(first.Initial == first.Abilities && first.Caps.Leadership >= first.Initial.Leadership);
        Assert.Equal(5, world.Officers.Count);
        Assert.Equal("training-identity", Assert.Single(world.Simulation.RandomStreams).Name);
        var receiver = new BattleSource(1, true);
        TraineeTriggers.OnCityCaptured(world, world.Settlements[3] with { OwnerId = null }, receiver, Rules.Personnel);
        TraineeTriggers.OnCityCaptured(world, world.Settlements[3] with { Kind = SettlementKind.Facility }, receiver, Rules.Personnel);
        Assert.Same(first, Student(world));
        TraineeTriggers.OnCityCaptured(world, world.Settlements[3] with { OwnerId = 2 }, receiver, Rules.Personnel);
        Assert.Equal(2, Student(world).Trigger);
        TraineeTriggers.OnMartialTacticDoubled(world, receiver, world.Officers[12], Rules.Personnel.Training!.Lessons[7], Rules.Personnel);
        Assert.Equal(11, Student(world).Trigger);
        Assert.Equal(12, Student(world).DiscovererId);
        Assert.Contains(6, Student(world).LearnedTactics);
        var martial = Student(world);
        TraineeTriggers.OnMartialTacticDoubled(world, receiver, world.Officers[11], Rules.Personnel.Training.Lessons[12], Rules.Personnel);
        var unit = new UnitState(10, 2, new(12, 2), 0) { CorpsId = 2 };
        TraineeTriggers.OnUnitDefeated(world, unit, receiver, Rules.Personnel);
        Assert.Same(martial, Student(world));
        TraineeTriggers.OnUnitDefeated(world, unit with { CorpsId = 42 }, receiver, Rules.Personnel);
        Assert.Equal(1, Student(world).Trigger);
        Assert.Single(world.Simulation.Trainees);
    }

    [Fact]
    public void DisabledAutomaticAndDelegatedTriggersDoNotConsumeAnyRandomness()
    {
        var paused = World().BeginMutation(companion: new() { TraineeDevelopmentEnabled = false });
        TraineeTriggers.OnOfficerCaptured(paused, new(1, true), Rules.Personnel);
        Assert.Empty(paused.Simulation.Trainees);
        Assert.Empty(paused.Simulation.RandomStreams);

        var world = World().BeginMutation();
        TraineeTriggers.OnOfficerCaptured(world, new(2, true), Rules.Personnel);
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), PersonnelRulebook.Empty);
        world.AddCorps(new(9, 1, 13, new(0, 0)) { Delegation = new GeneralDelegation() });
        world.Replace(world.Settlements[3] with { CorpsId = 9 });
        TraineeTriggers.OnOfficerCaptured(world, new(3, true), Rules.Personnel);
        Assert.Empty(world.Simulation.Trainees);
        Assert.Empty(world.Simulation.RandomStreams);
    }

    [Theory]
    [InlineData(OfficerStatus.Captive, 12)]
    [InlineData(OfficerStatus.Free, 13)]
    public void ReplacingTheIntroducerOnlyChangesDiscoveryWhenTheOfficerHasLeft(OfficerStatus status, int discovery)
    {
        var world = Entry();
        Set(world, Student(world) with { Stage = TraineeStage.Waiting, DiscovererId = 12,
            MentorId = null, Remaining = 0, Evaluation = 0 });
        world.Replace(world.Officers[12] with { Status = status, OwnerId = status == OfficerStatus.Free ? null : 1,
            SettlementId = status == OfficerStatus.Free ? 1 : 2 });
        TraineeDevelopment.EnterControl(world, Rules, []);
        Assert.Equal(TrainingChoice.Mentor, world.Simulation.PendingTraining!.Choice);
        Assert.Equal(13, Student(world).IntroducerId);
        Assert.Equal(discovery, Student(world).DiscovererId);
    }

    [Fact]
    public void PendingChoicesAreOwnedByTheSeatAndResumeOnce()
    {
        var state = World();
        var world = state.BeginMutation();
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), Rules.Personnel);
        var candidate = Student(world);
        state.Commit(world);
        var engine = new SimulationEngine(state, Rules);
        Assert.Null(engine.GetPendingResponse());
        Assert.Same(candidate, engine.Snapshot.Simulation.Trainees[1]);
        for (int i = 0; i < 2; i++)
        {
            Next(engine);
            Assert.Null(engine.GetPendingResponse());
        }
        Next(engine);
        var request = engine.GetPendingResponse()!;
        Assert.Equal("training", request.Kind);
        var prompt = Assert.IsType<ResponsePrompt<TrainingPrompt>>(request.Prompt).Value;
        Assert.Equal(TrainingChoice.Mentor, prompt.Choice);
        Assert.Equal(new[] { 11, 12, 13 }, prompt.Options);
        Assert.False(engine.Snapshot.Simulation.CanPersist);
        var before = engine.Snapshot;
        var command = new ChooseTrainingCommand(Guid.NewGuid(), 1, 0, TrainingChoice.Mentor, 11);
        Assert.Equal(CommandRejection.NotActiveController, engine.Execute(new("ai"), command).Submission.Rejection);
        Assert.Equal(CommandRejection.InvalidDecision, engine.Execute(new("player"), command with { Selection = 22 }).Submission.Rejection);
        Assert.Equal(CommandRejection.InvalidDecision, engine.Execute(new("player"), command with { Choice = TrainingChoice.Lesson }).Submission.Rejection);
        Assert.True(request.HasSameDecision(engine.GetPendingResponse()));
        StateAssert.Equal(before, engine.Snapshot);
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        Assert.False(request.HasSameDecision(engine.GetPendingResponse()));
        Assert.False(engine.Execute(new("player"), command).Submission.Accepted);
        Assert.True(engine.Execute(new("player"), new ChooseTrainingCommand(Guid.NewGuid(), 1, 1, TrainingChoice.Policy, 2)).Submission.Accepted);
        var active = engine.Snapshot.Simulation.Trainees[1];
        Assert.Equal(11, active.MentorId);
        Assert.Equal(9, active.Remaining);
        Assert.Equal(2, active.Evaluation);
        Assert.Equal(candidate.Abilities, active.Abilities);
        Assert.True(engine.Snapshot.Simulation.CanPersist);
        Assert.Equal(5, engine.Snapshot.Officers.Count);
        var restored = new SimulationEngine(WorldState.Restore(engine.CaptureStableState()), Rules);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
        EventAssert.Equal(Next(engine).Events, Next(restored).Events);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
    }

    [Fact]
    public void TwoPlayersOwnIndependentCandidatesAndHandoverOnlyClearsOne()
    {
        var state = World(twoPlayers: true);
        var world = state.BeginMutation();
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), Rules.Personnel);
        TraineeTriggers.OnOfficerCaptured(world, new(2, true), Rules.Personnel);
        var first = Student(world).Identity;
        var second = world.Simulation.Trainees[2].Identity;
        Assert.NotEqual(first.PortraitKey, second.PortraitKey);
        Assert.NotEqual(first.Surname, second.Surname);
        state.Commit(world);
        var engine = new SimulationEngine(state, Rules);
        engine.SetForceControl(1, ControllerKind.Automatic);
        Assert.Equal(2, Assert.Single(engine.Snapshot.Simulation.Trainees).Key);
        for (int i = 0; i < 10 && engine.GetPendingResponse() is null; i++) Next(engine);
        Assert.Equal(2, engine.GetPendingResponse()!.Owner.ForceId);
        Assert.DoesNotContain(1, engine.Snapshot.Simulation.Trainees.Keys);
    }

    [Fact]
    public void CapturedMentorIsReplacedAtSameCountdownAndNormalGrowthStillRuns()
    {
        var world = Entry();
        PersonnelTransitions.Capture(world, 12, 2, null, Rules.Personnel, []);
        var before = Student(world);
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), Rules.Personnel);
        Assert.Same(before, Student(world));
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        var pending = world.Simulation.PendingTraining!;
        Assert.Equal(TrainingChoice.Mentor, pending.Choice);
        Assert.Equal(new[] { 11, 13 }, pending.Options);
        Assert.Equal(8, Student(world).Remaining);
        Assert.Equal(CommandRejection.None, TraineeDevelopment.Respond(world, new(Guid.NewGuid(), 1, 0, TrainingChoice.Mentor, 13), Rules, events));
        Assert.Equal(CommandRejection.None, TraineeDevelopment.Respond(world, new(Guid.NewGuid(), 1, 1, TrainingChoice.Policy, 0), Rules, events));
        Assert.Equal(8, Student(world).Remaining);
        Assert.Equal(13, Student(world).MentorId);
        Assert.NotEqual(before.Abilities, Student(world).Abilities);
        Assert.Equal(TrainingNotice.ChangedMentor, Assert.Single(events.OfType<TraineeEvent>()).Notice);
        Assert.Equal(1, Student(world).ForceId);
        WorldInvariants.Validate(world);
    }
}
