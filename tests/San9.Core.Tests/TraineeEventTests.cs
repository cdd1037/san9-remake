using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed partial class TraineeTests
{
    private static WorldMutation EventWorld(int variant, ulong seed)
    {
        var world = Entry(variant == 1 ? 3 : 6, seed);
        var student = Student(world) with { Policy = TrainingPolicy.Strict, Evaluation = 2,
            Identity = new("陶", "月", "face-f", 2, true, 161) };
        switch (variant)
        {
            case 2: student = student with { MentorId = 11, Policy = TrainingPolicy.Personal }; break;
            case 3: world.Replace(world.Officers[12] with { BaseAbilities = new(15, 18, 30, 30) }); break;
            case 4: student = student with { Ambition = 14, Evaluation = 1 }; break;
        }
        Set(world, student);
        return world;
    }

    [Theory]
    [InlineData(1, 0, 22)]
    [InlineData(2, 0, 21)]
    [InlineData(3, 0, 111)]
    [InlineData(4, 0, 48)]
    [InlineData(5, 1, 0)]
    [InlineData(6, 0, 132)]
    [InlineData(7, 0, 12)]
    [InlineData(8, 0, 3)]
    [InlineData(9, 0, 79)]
    [InlineData(10, 0, 0)]
    [InlineData(11, 0, 4)]
    [InlineData(12, 0, 9)]
    [InlineData(13, 0, 113)]
    [InlineData(14, 0, 2)]
    [InlineData(15, 2, 10)]
    [InlineData(16, 3, 63)]
    [InlineData(17, 2, 6)]
    [InlineData(18, 0, 63)]
    [InlineData(19, 4, 14)]
    [InlineData(20, 2, 631)]
    [InlineData(21, 0, 90)]
    [InlineData(22, 0, 6)]
    [InlineData(23, 4, 69)]
    [InlineData(24, 0, 116)]
    [InlineData(25, 0, 14)]
    [InlineData(26, 0, 25)]
    [InlineData(27, 0, 52)]
    public void EveryResultHasADeterministicPathAndOnlyTheFirstHitRuns(int expected, int variant, ulong seed)
    {
        var world = EventWorld(variant, seed);
        var before = Student(world);
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        if (expected == 25)
        {
            var pending = world.Simulation.PendingTraining!;
            Assert.Equal(TrainingChoice.Lesson, pending.Choice);
            Assert.Contains(pending.Fallback!.Value, pending.Options);
            Assert.NotEqual(15, pending.Fallback);
            Assert.Equal(CommandRejection.InvalidDecision, TraineeDevelopment.Respond(world,
                new(Guid.NewGuid(), 1, 0, TrainingChoice.Lesson, 16), Rules, events));
            Assert.Same(pending, world.Simulation.PendingTraining);
            Assert.Equal(CommandRejection.None, TraineeDevelopment.Respond(world,
                new(Guid.NewGuid(), 1, 0, TrainingChoice.Lesson, pending.Options[^1]), Rules, events));
        }
        var result = Assert.Single(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Event);
        Assert.Equal(expected, result.EventId);
        var after = Student(world);
        Assert.Equal(expected <= 14 ? new[] { expected } : Array.Empty<int>(), after.History);
        Assert.Equal(expected is 9 or 11 or 12, after.Away);
        Assert.Equal(expected == 5, after.Extended);
        Assert.Equal(5, after.Remaining);
        if (expected == 5)
        {
            Assert.Equal(before.Abilities, after.Abilities);
            Assert.DoesNotContain(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Midpoint);
        }
        if (expected is 6 or 8)
        {
            Assert.Equal(new[] { 13 }, world.Simulation.PendingTraining!.Options);
            Assert.Equal(expected, world.Simulation.PendingTraining!.ChangingEvent);
        }
        else Assert.Null(world.Simulation.PendingTraining);
        if (expected == 3) Assert.True(after.Evaluation is 0 or 4);
        else Assert.Equal(expected switch
        {
            1 => 0, 2 => 4, 4 or 16 or 18 or 20 or 22 => 3,
            15 or 17 or 19 or 21 or 24 => 1, 23 => 2, _ => before.Evaluation
        }, after.Evaluation);
        if (expected is 26 or 27)
        {
            int tactic = Assert.Single(result.Learned);
            Assert.Contains(tactic, after.LearnedTactics);
            int category = Rules.Personnel.Training!.Lessons[tactic].Category!.Value;
            Assert.InRange(after.Proficiencies[category], 100, 149);
            Assert.Empty(after.MasteredCategories);
            if (expected == 26) Assert.True(TrainingStats.BasicLesson(tactic));
            if (expected == 27) Assert.Empty(result.MentorLearned);
        }
        WorldInvariants.Validate(world);
    }

    [Theory]
    [InlineData(132, 6)]
    [InlineData(3, 8)]
    public void LaterCandidateCanTriggerAChangeWithoutRestrictingTheChoice(ulong seed, int expected)
    {
        var world = EventWorld(0, seed);
        world.Replace(world.Officers[13] with { BaseAbilities = world.Officers[12].BaseAbilities });
        // The mentor's strongest ability is politics (55). The challenger has lower leadership.
        world.Replace(world.Officers[22] with { OwnerId = 1, SettlementId = 1, BaseAbilities = new(60, 46, 60, 45) });
        TraineeDevelopment.EnterControl(world, Rules, []);
        var pending = Assert.IsType<TrainingDecision>(world.Simulation.PendingTraining);
        Assert.Equal(expected, pending.ChangingEvent);
        Assert.Equal(new[] { 13, 22 }, pending.Options);
    }

    [Fact]
    public void HigherLeadershipAloneCannotDisplaceAPoliticsMentor()
    {
        var world = EventWorld(0, 3);
        world.Replace(world.Officers[13] with { BaseAbilities = new(35, 46, 55, 90) });
        TraineeDevelopment.EnterControl(world, Rules, []);
        Assert.DoesNotContain(8, Student(world).History);
    }

    [Theory]
    [InlineData(2, true, false)]
    [InlineData(3, true, false)]
    [InlineData(5, false, false)]
    [InlineData(0, false, true)]
    public void AbsenceFreezesCountdownAndReturnSkipsNewEvents(ulong seed, bool returns, bool lost)
    {
        var world = Entry(5, seed);
        Set(world, Student(world) with { Away = true, History = [11] });
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        if (lost)
        {
            Assert.Empty(world.Simulation.Trainees);
            Assert.Equal(TrainingNotice.Lost, Assert.Single(events.OfType<TraineeEvent>()).Notice);
            return;
        }
        Assert.Equal(!returns, Student(world).Away);
        Assert.Equal(5, Student(world).Remaining);
        Assert.Equal(returns, events.OfType<TraineeEvent>().Any(e => e.Notice == TrainingNotice.Returned));
        Assert.DoesNotContain(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Event);
        Assert.Null(world.Simulation.PendingTraining);
    }

    [Fact]
    public void AwaitingPlacementIsIdempotentAndCreatesAnOrdinaryOfficerOnce()
    {
        var world = Entry(1);
        var town = world.Settlements[1];
        world.Replace(town with { Durability = 0 });
        var student = Student(world) with { Evaluation = 4, Injury = 2, MasteredCategories = [2, 4], LearnedTactics = [7] };
        Set(world, student);
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        Assert.Equal(TraineeStage.AwaitingPlacement, Student(world).Stage);
        var waiting = Student(world);
        TraineeDevelopment.EnterControl(world, Rules, events);
        TraineeTriggers.OnOfficerCaptured(world, new(3, true), Rules.Personnel);
        Assert.Same(waiting, Student(world));
        Assert.Empty(world.Simulation.Graduates);
        world.Replace(town);
        Assert.Equal(3, world.ForcePersonnel(1).Serving);
        Assert.Equal(3, world.OwnedOfficers(1).Count());
        TraineeDevelopment.EnterControl(world, Rules, events);
        TraineeDevelopment.EnterControl(world, Rules, events);
        Assert.Single(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Completed);
        Assert.Single(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Promoted);
        Assert.Empty(world.Simulation.Trainees);
        Assert.Equal(51, Assert.Single(world.Simulation.Graduates).Key);
        var person = world.Officers[51];
        Assert.Equal(1, person.SettlementId);
        Assert.Equal(97, person.Loyalty);
        Assert.Equal(0, person.Injury);
        Assert.Equal(190, person.AppearanceYear);
        Assert.Equal(175, person.BirthYear);
        Assert.Equal(OfficerStatus.Serving, person.Status);
        Assert.Equal(student.Abilities, person.BaseAbilities);
        Assert.Equal(student.LearnedTactics, person.LearnedTactics);
        Assert.Equal(4, world.ForcePersonnel(1).Serving);
        Assert.Equal(4, world.OwnedOfficers(1).Count());
        Assert.Contains(person, world.SettlementMembers(1));
        WorldInvariants.Validate(world);
    }
}
