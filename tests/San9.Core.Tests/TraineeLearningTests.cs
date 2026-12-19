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
    public void OnlyAssignedPortraitsOutsideTheFullRosterCanBeDrawn()
    {
        var book = Training();
        var catalog = book.Catalog with { Portraits = [new("special", PortraitGender.Unspecified),
            new("taken", PortraitGender.Male), new("user/free", PortraitGender.Female)] };
        var rules = new TraineeRules(catalog, book.Lessons, book.OfficerNames,
            new Dictionary<int, string> { [22] = "taken", [999] = "user/free" });
        var world = World().BeginMutation();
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
        Assert.Equal(after == 5, events.OfType<TraineeEvent>().Any(e => e.Notice == TrainingNotice.Midpoint));
    }

    [Fact]
    public void MentorPersonalityFiltersProficiencyCandidatesAndStrongTriggerGrantsHighestRank()
    {
        var world = Entry();
        var trainee = Student(world) with { LearnedTactics = [0], MasteredCategories = [1] };
        var mentor = world.Officers[11];
        var book = Training();
        bool Eligible(int personality, int group) => TraineeDevelopment.EligibleCategory(trainee,
            mentor with { Personality = personality }, book, group, 1000);
        Assert.True(Eligible(0, 8));
        Assert.False(Eligible(1, 1));
        Assert.True(Eligible(2, 1));
        Assert.False(Eligible(2, 0));
        Assert.True(Eligible(3, 0));
        Assert.True(Eligible(3, 4));
        Assert.False(Eligible(3, 8));
        var known = TraineeGeneration.InitialTactics(book, mentor, 6, new TrainingRolls(world, new(50, 70, 50, 80)));
        Assert.True(known.IsSupersetOf([0, 1, 2]));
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
    [InlineData(0, 32, false)]
    [InlineData(3, 9, true)]
    public void GroupStudyPreservesRollOrderAndOnlySharesTheFirstSuccess(ulong seed, int draws, bool success)
    {
        var world = Entry(seed: seed);
        var mentor = world.Officers[11] with { LearnedTactics = [], BaseAbilities = new(1, 1, 1, 1) };
        var lessons = new TrainingLessons(Training(), mentor, Student(world));
        var rolls = new TrainingRolls(world, Student(world).Abilities);
        var result = lessons.Study(7, rolls);
        Assert.Equal(draws, rolls.Index);
        Assert.Equal(success, result.FailedTacticId is null);
        Assert.Equal(success ? [true, false, false] : Array.Empty<bool>(), result.Successes.Select(item => item.TeachMentor));
        if (success) Assert.False(result.TeachingFailed);
    }
}
