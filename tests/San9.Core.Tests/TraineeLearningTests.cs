using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed partial class TraineeTests
{
    [Fact]
    public void AgeWeightsAreIndependentOfTheAvailablePortraits()
    {
        var buckets = Enumerable.Range(0, 100).Select(TraineeGeneration.AgeBracket).GroupBy(x => x)
            .Select(g => (g.Key.Minimum, g.Key.Count, g.Count())).ToArray();
        Assert.Equal([(15, 3, 14), (18, 3, 18), (21, 4, 32), (25, 5, 28), (30, 3, 8)], buckets);
    }

    [Fact]
    public void OriginalSelectionKeepsTheIdentitySequenceAndCustomPercentUsesTheFirstRoll()
    {
        var book = Training();
        var catalog = book.Catalog with { Portraits = book.Catalog.Portraits.Add(new("second-f", PortraitGender.Female)) };
        var rules = new TraineeRules(catalog, book.Lessons, book.OfficerNames);
        TraineeIdentity Draw(int percent)
        {
            var world = World(47).BeginMutation(companion: new() { TraineeFemalePercent = percent });
            var actor = world.Officers[11];
            return TraineeGeneration.Generate(world, rules, 1, actor, actor, 3)!.Identity;
        }

        // The first identity roll selects portrait index 2 out of 3, or 89 out of 100.
        Assert.Equal(new TraineeIdentity("陶", "月", "second-f", 2, true, 164), Draw(-1));
        Assert.Equal("face-m", Draw(89).PortraitKey);
        Assert.Equal("second-f", Draw(90).PortraitKey);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(100, true)]
    public void ExclusiveGenderKeepsTheWaitingCandidateWhenItsLastPortraitIsTaken(int percent, bool female)
    {
        var world = World().BeginMutation(companion: new() { TraineeFemalePercent = percent });
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), Rules.Personnel);
        var first = Student(world);
        Assert.Equal(female, first.Identity.Female);
        var before = world.Simulation.RandomStreams;
        TraineeTriggers.OnOfficerCaptured(world, new(1, true), Rules.Personnel);
        Assert.Same(first, Student(world));
        Assert.Equal(before, world.Simulation.RandomStreams);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void OnlyAssignedPortraitsOutsideTheFullRosterCanBeDrawn(int percent)
    {
        var book = Training();
        var catalog = book.Catalog with { Portraits = [new("special", PortraitGender.Unspecified),
            new("taken", PortraitGender.Male), new("user/free", PortraitGender.Female)] };
        var rules = new TraineeRules(catalog, book.Lessons, book.OfficerNames,
            new Dictionary<int, string> { [22] = "taken", [999] = "user/free" });
        var world = World().BeginMutation(companion: new() { TraineeFemalePercent = percent });
        world.Replace(world.Officers[22] with { IsDormant = true });
        var actor = world.Officers[11];
        var first = TraineeGeneration.Generate(world, rules, 1, actor, actor, 3)!;
        Assert.Equal("user/free", first.Identity.PortraitKey);
        Assert.True(first.Identity.Female);
        Set(world, first);
        var before = world.Simulation.RandomStreams;
        Assert.Null(TraineeGeneration.Generate(world, rules, 1, actor, actor, 3));
        Assert.Equal(before, world.Simulation.RandomStreams);
        Assert.Same(first, Student(world));
    }

    [Fact]
    public void ExhaustedNamesUseOtherGenderAndOccupiedPortraitsCannotBeReused()
    {
        var world = World().BeginMutation();
        var book = Training();
        var catalog = book.Catalog with { Surnames = [new("陈", 1)], MaleNames = ["平"], FemaleNames = ["月"] };
        var one = new TraineeRules(catalog, book.Lessons, book.OfficerNames);
        var actor = world.Officers[11];
        var first = TraineeGeneration.Generate(world, one, 1, actor, actor, 3)!;
        Assert.Equal("陈月", first.Identity.Name);
        Assert.Equal("face-f", first.Identity.PortraitKey);
        Set(world, first);
        var next = new TraineeRules(catalog with { FemaleNames = ["月", "清"] }, book.Lessons, book.OfficerNames);
        Assert.Null(TraineeGeneration.Generate(world, next, 2, world.Officers[21], world.Officers[21], 3));
        Assert.Null(TraineeGeneration.Generate(world, next, 1, actor, actor, 3));
        Assert.Null(TraineeGeneration.Generate(world, one, 2, world.Officers[21], world.Officers[21], 3));
        Assert.Same(first, Student(world));
    }

    [Fact]
    public void ActivationPolicyAndGrowthRespectFloorsAndRoundAllFourFields()
    {
        Assert.Equal(78, TraineeDevelopment.ActivationChance(1, 12));
        Assert.Equal(10, TraineeDevelopment.ActivationChance(12, 110));
        Assert.Equal(130, TraineeDevelopment.Multiplier(0, TrainingPolicy.Strict, 1));
        Assert.Equal(155, TraineeDevelopment.Multiplier(2, TrainingPolicy.Balanced, 0));
        Assert.Equal(105, TraineeDevelopment.Multiplier(3, TrainingPolicy.Personal, 2));
        Assert.Equal(80, TraineeDevelopment.Multiplier(0, TrainingPolicy.Balanced, 3));
        Assert.Equal(0, TraineeDevelopment.Multiplier(0, TrainingPolicy.Strict, 4));
        Assert.Equal(new(3, 3, 3, 3), TraineeDevelopment.Distribute(new(100, 100, 100, 100), 9));
        Assert.Equal(new(4, 3, 2, 1), TraineeDevelopment.Distribute(new(80, 60, 40, 20), 10));
        Assert.Equal(new(3, 2, 2, 1), TraineeDevelopment.Distribute(new(80, 60, 40, 20), 5));
    }

    [Theory]
    [InlineData(9, 8, true)]
    [InlineData(8, 7, false)]
    [InlineData(7, 6, true)]
    [InlineData(6, 5, false)]
    [InlineData(5, 4, true)]
    [InlineData(4, 3, false)]
    [InlineData(3, 2, true)]
    [InlineData(2, 1, false)]
    public void GrowthRespectsCountdownAndCapsEvenWithWorstEvaluation(int before, int after, bool grows)
    {
        var world = Entry(before);
        var student = Student(world) with { History = [1, 3, 4], Policy = TrainingPolicy.Strict, Evaluation = 4,
            Caps = Student(world).Initial with { Leadership = 52 } };
        Set(world, student);
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        Assert.Equal(after, Student(world).Remaining);
        Assert.Equal(grows ? student.Caps : student.Initial, Student(world).Abilities);
        Assert.Equal(student.Proficiencies, Student(world).Proficiencies);
        Assert.Empty(world.Simulation.RandomStreams);
        Assert.Equal(after == 5, events.OfType<TraineeEvent>().Any(e => e.Notice == TrainingNotice.Midpoint));
    }

    [Fact]
    public void BoldMentorPracticesThreeOtherCategoriesWhenStudentOnlyKnowsInfantry()
    {
        var world = Entry(seed: 6);
        var student = Student(world) with { LearnedTactics = [0] };
        Set(world, student);
        List<DomainEvent> events = [];
        TraineeDevelopment.EnterControl(world, Rules, events);
        Assert.Empty(events);
        Assert.Null(world.Simulation.PendingTraining);
        var after = Student(world);
        Assert.Equal(8, after.Remaining);
        Assert.Equal(student.LearnedTactics, after.LearnedTactics);
        Assert.Equal(0, after.Proficiencies[0]);
        Assert.Equal(3, after.Proficiencies.Count(v => v > 0));
        Assert.All(after.Proficiencies.Where(v => v > 0), gain => Assert.InRange(gain, 21, 34));
        Assert.Equal("training-proficiency", Assert.Single(world.Simulation.RandomStreams).Name);
    }

    [Fact]
    public void MentorPersonalityFiltersProficiencyCandidates()
    {
        var world = Entry();
        var trainee = Student(world) with { LearnedTactics = [0, 8], MasteredCategories = [1, 2] };
        var mentor = world.Officers[11] with { LearnedTactics = [12, 16] };
        var book = Training();
        bool Preferred(int personality, int group) => TraineeDevelopment.PreferredCategory(trainee,
            mentor with { Personality = personality }, book, group);
        Assert.True(Preferred(0, 2));
        Assert.False(Preferred(1, 0));
        Assert.True(Preferred(1, 1));
        Assert.True(Preferred(2, 1));
        Assert.False(Preferred(2, 0));
        Assert.False(Preferred(2, 2));
        Assert.True(Preferred(3, 0));
        Assert.True(Preferred(3, 4));
        Assert.False(Preferred(3, 2));
        Assert.False(Preferred(3, 8));
    }

    [Theory]
    [InlineData(109, 6, 1)]
    [InlineData(110, 6, 2)]
    [InlineData(119, 6, 2)]
    [InlineData(120, 6, 3)]
    [InlineData(120, 5, 2)]
    public void InitialInfantryRankDependsOnLeadershipAndIntelligenceAndCannotExceedTrigger(
        int total, int trigger, int count)
    {
        var world = Entry();
        var rolls = new TrainingRolls(world, new(50, 50, 50, total - 50));
        var known = TraineeGeneration.InitialTactics(Training(), world.Officers[11], trigger, rolls);
        Assert.Equal(Enumerable.Range(0, count), known.Where(id => id < 3));
    }

    [Fact]
    public void PersonalPracticeFillsTwoVacanciesAtHalfGainAfterMastery()
    {
        var world = Entry(7, 1606);
        world.Replace(world.Officers[12] with { BaseAbilities = new(70, 70, 70, 70) });
        Set(world, Student(world) with
        {
            Policy = TrainingPolicy.Personal, History = [1, 3, 4],
            LearnedTactics = [2, 5, 8, 11, 14, 18, 22], MasteredCategories = [0, 1, 2, 3, 4, 5, 6, 7]
        });
        TraineeDevelopment.EnterControl(world, Rules, []);
        var after = Student(world);
        // Base gains in draw order: 35, 43, 35, 43. Only category 8 lacks mastery.
        Assert.Equal([52, 43], after.Proficiencies.Skip(7));
        Assert.Equal([26, 32], after.Proficiencies.Take(7).Where(v => v > 0).Order());
        Assert.Equal(new TrainingPractice(7, 52), after.MidpointPractice);
        Assert.Equal("training-proficiency", Assert.Single(world.Simulation.RandomStreams).Name);
    }

    [Theory]
    [InlineData(1000, 0)]
    [InlineData(1000, 999)]
    [InlineData(1000, 1000)]
    [InlineData(600, 599)]
    public void RecklessMentorSkipsCappedCategoriesAndStopsWhenNoneRemain(int cap, int last)
    {
        var world = Entry(7, 6, new(TreasureRulebook.Empty, new([]), new(100) { TacticProficiencyCap = cap }));
        world.Replace(world.Officers[12] with { Personality = 0 });
        Set(world, Student(world) with
        {
            LearnedTactics = [30], Proficiencies = [cap, cap, cap, cap, cap, cap, cap, cap, last]
        });
        TraineeDevelopment.EnterControl(world, Rules, []);
        var after = Student(world);
        Assert.Equal(6, after.Remaining);
        Assert.All(after.Proficiencies.Take(8), value => Assert.Equal(cap, value));
        if (last == 0) Assert.InRange(after.Proficiencies[8], 25, 34);
        else Assert.Equal(cap, after.Proficiencies[8]);
        Assert.Empty(world.Simulation.RandomStreams);
        if (last == cap) Assert.Null(after.MidpointPractice);
        else Assert.True(after.MidpointPractice is { Category: 8, Gain: > 1 });
    }

    [Fact]
    public void LessonCandidatesFollowCurriculumPositionsNotOfficerTacticIds()
    {
        var world = Entry();
        var book = Training(400);
        var teacher = world.Officers[11] with { LearnedTactics = book.Catalog.Curriculum.ToImmutableSortedSet() };
        var lessons = new TrainingLessons(book, teacher, Student(world));
        Assert.Equal(Enumerable.Range(1, 14), lessons.Available);
        Assert.Equal(new[] { 0, 31, 16, 15, 12, 9, 9, 3, 3, 3, 3, 4, 1, 5, 2 },
            Enumerable.Range(0, 15).Select(i => lessons.Candidates(i).Count()));
        Assert.Equal([19, 20, 21, 24], lessons.Candidates(11));
        var none = new TrainingLessons(book, teacher with { LearnedTactics = [] }, Student(world));
        Assert.Equal(Enumerable.Range(0, 31), none.Candidates(0));
        Assert.Empty(none.Candidates(2));
        Assert.Empty(none.Candidates(3));
    }

    [Fact]
    public void LessonMenusKeepTheFallbackAmongOfferedConcreteLessons()
    {
        var rolls = new TrainingRolls(Entry());
        Assert.Empty(TrainingLessons.Menu([0, 1], false, rolls).Options);
        Assert.Equal([0, 1, 15], TrainingLessons.Menu([0, 1], true, rolls).Options.ToArray());
        Assert.Equal([1, 3, 4, 7], TrainingLessons.Menu([1, 3, 4, 7], false, rolls).Options.ToArray());
        var menu = TrainingLessons.Menu([.. Enumerable.Range(1, 14)], true, rolls);
        Assert.Equal(4, menu.Options.Distinct().Count());
        Assert.Contains(menu.Options, i => i <= 6);
        Assert.Contains(menu.Options, i => i is >= 7 and <= 14);
        Assert.Contains(menu.Fallback!.Value, menu.Options);
        Assert.NotEqual(15, menu.Fallback);
    }

    [Fact]
    public void LessonThresholdsRespectMinimumsAndPenalty()
    {
        Assert.Equal((98, 55), TrainingLessons.Thresholds(true, 300, 70, 50, 0, 0, 0));
        Assert.Equal((52, 10), TrainingLessons.Thresholds(false, 300, 70, 20, 0, 0, 10));
    }

    [Theory]
    // The group rolls are 5 and 4 respectively, even for a mentor with all abilities at 1.
    [InlineData(196, 32, false)]
    [InlineData(82, 9, true)]
    public void GroupStudyPreservesRollOrderAndSharesEveryUnknownTactic(ulong seed, int draws, bool success)
    {
        var world = Entry(seed: seed);
        var mentor = world.Officers[11] with { LearnedTactics = [], BaseAbilities = new(1, 1, 1, 1) };
        var lessons = new TrainingLessons(Training(), mentor, Student(world));
        var rolls = new TrainingRolls(world, Student(world).Abilities);
        var result = lessons.Study(7, rolls);
        Assert.Equal(draws, rolls.Index);
        Assert.Equal(success, result.FailedTacticId is null);
        Assert.Equal(success ? [true, true, true] : Array.Empty<bool>(), result.Successes.Select(item => item.TeachMentor));
        if (success) Assert.False(result.TeachingFailed);
    }

    [Fact]
    public void GroupSuccessOnlyRewardsTheMentorForNewTactics()
    {
        var world = Entry(5, seed: 82);
        world.Replace(world.Officers[12] with { LearnedTactics = [0] });
        world.SetSimulation(world.Simulation with
        {
            Boundary = SimulationBoundary.AwaitingDecision,
            PendingTraining = new(1, TrainingChoice.Lesson, [1, 7, 15], 6, Fallback: 1)
        });
        List<DomainEvent> events = [];
        Assert.Equal(CommandRejection.None, TraineeDevelopment.Respond(world,
            new(Guid.NewGuid(), 1, 0, TrainingChoice.Lesson, 1), Rules, events));
        var result = Assert.Single(events.OfType<TraineeEvent>(), e => e.EventId == 25);
        Assert.Equal(new[] { 0, 1, 2 }, result.Learned);
        Assert.Equal(new[] { 1, 2 }, result.MentorLearned);
        var mentor = world.Officers[12];
        Assert.Equal(result.Learned, mentor.LearnedTactics.ToArray());
        Assert.InRange(Student(world).Proficiencies[0] - mentor.TacticProficiencies[0], 100, 149);
    }
}
