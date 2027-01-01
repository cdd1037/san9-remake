using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public enum TraineeStage { Waiting, Training, AwaitingPlacement }
public enum TrainingPolicy { Balanced, Strict, Personal }
public enum TrainingChoice { Mentor, Policy, Lesson }
public enum TrainingNotice { Discovered, Started, ChangedMentor, Event, Returned, Lost, Midpoint, Completed, Promoted }

public sealed record TraineeIdentity(
    [property: JsonRequired] string Surname, [property: JsonRequired] string GivenName,
    [property: JsonRequired] string PortraitKey, [property: JsonRequired] int FlagGlyph,
    [property: JsonRequired] bool Female, [property: JsonRequired] int BirthYear)
{
    [JsonIgnore] public string Name => Surname + GivenName;
}

public sealed record TrainingPractice([property: JsonRequired] int Category, [property: JsonRequired] int Gain);

/// <summary>Only apprentices have this state. A waiting apprentice is not visible to military or personnel queries.</summary>
public sealed record TraineeState
{
    [JsonRequired] public required int ForceId { get; init; }
    [JsonRequired] public required int Trigger { get; init; }
    [JsonRequired] public required int DiscovererId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SubstituteIntroducerId { get; init; }
    [JsonIgnore] public int IntroducerId => SubstituteIntroducerId ?? DiscovererId;
    [JsonRequired] public required TraineeIdentity Identity { get; init; }
    [JsonRequired] public required OfficerAbilities Initial { get; init; }
    [JsonRequired] public required OfficerAbilities Abilities { get; init; }
    [JsonRequired] public required OfficerAbilities Caps { get; init; }
    [JsonRequired] public int Affinity { get; init; }
    [JsonRequired] public int Righteousness { get; init; }
    [JsonRequired] public int Ambition { get; init; }
    [JsonRequired] public int Personality { get; init; }
    [JsonRequired] public int LifespanTier { get; init; }
    [JsonRequired] public int Injury { get; init; }
    [JsonRequired] public ImmutableSortedSet<int> LearnedTactics { get; init; } = [];
    [JsonRequired] public ImmutableArray<int> Proficiencies { get; init; } = [0,0,0,0,0,0,0,0,0];
    [JsonRequired] public ImmutableArray<int> MasteredCategories { get; init; } = [];
    [JsonRequired] public TraineeStage Stage { get; init; }
    [JsonRequired] public int? MentorId { get; init; }
    [JsonRequired] public TrainingPolicy Policy { get; init; }
    [JsonRequired] public int Evaluation { get; init; }
    [JsonRequired] public int Remaining { get; init; }
    [JsonRequired] public bool Extended { get; init; }
    [JsonRequired] public bool Away { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrainingPractice? MidpointPractice { get; init; }
    [JsonRequired] public ImmutableArray<int> History { get; init; } = [];

    [JsonIgnore] public OfficerAbilities Current
    {
        get
        {
            int Value(int v) => Math.Max(1, v * (10 - Injury) / 10);
            return new(Value(Abilities.War), Value(Abilities.Intelligence), Value(Abilities.Politics), Value(Abilities.Leadership));
        }
    }
}

public sealed record TraineeGraduate(
    [property: JsonRequired] TraineeIdentity Identity, [property: JsonRequired] int ForceId,
    [property: JsonRequired] int RulerId, [property: JsonRequired] int? CountryTitleId,
    [property: JsonRequired] int DiscovererId, [property: JsonRequired] int MentorId,
    [property: JsonRequired] TrainingPolicy Policy, [property: JsonRequired] GameClock Date,
    [property: JsonRequired] OfficerAbilities Initial, [property: JsonRequired] OfficerAbilities Final,
    [property: JsonRequired] ImmutableArray<int> Proficiencies, [property: JsonRequired] ImmutableArray<int> History);

// In-memory continuation only. Never regenerate a menu or advance a second time on response.
public sealed record TrainingDecision(int ForceId, TrainingChoice Choice, ImmutableArray<int> Options,
    int RollIndex, int? SelectedMentor = null, int? Fallback = null, int? ChangingEvent = null);

public sealed record TrainingPrompt(TrainingChoice Choice, ImmutableArray<int> Options, int? SelectedMentor, int? ChangingEvent);

public sealed record ChooseTrainingCommand(Guid CommandId, int IssuerId, long Sequence, TrainingChoice Choice, int Selection)
    : GameCommand(CommandId, IssuerId, Sequence);

public sealed record TraineePromotion(OfficerState Officer, TraineeGraduate Graduate);

public sealed record TraineeEvent(GameClock Clock, int ForceId, TraineeIdentity Identity, TrainingNotice Notice,
    int? MentorId = null, int? EventId = null) : DomainEvent
{
    public TraineePromotion? Promotion { get; init; }
    public int? OfficerId => Promotion?.Officer.Id;
    public ImmutableArray<int> Learned { get; init; } = [];
    public ImmutableArray<int> MentorLearned { get; init; } = [];
    public int? Lesson { get; init; }
    public int? FailedTacticId { get; init; }
    public bool TeachingFailed { get; init; }
    public TrainingPractice? Practice { get; init; }
}

public sealed class TraineeRules
{
    public TraineeCatalog Catalog { get; }
    public ImmutableArray<TacticRule> Lessons { get; }
    public ImmutableDictionary<int, string> OfficerNames { get; }
    public ImmutableDictionary<int, string> OfficerPortraits { get; }

    public TraineeRules(TraineeCatalog catalog, IEnumerable<TacticRule> tactics, IReadOnlyDictionary<int, string> names,
        IReadOnlyDictionary<int, string>? portraits = null)
    {
        var byId = tactics.ToDictionary(t => t.Id);
        catalog.Validate(byId.Values);
        Catalog = catalog;
        Lessons = catalog.Curriculum.Select(id => byId[id]).ToImmutableArray();
        OfficerNames = names.ToImmutableDictionary();
        OfficerPortraits = portraits?.ToImmutableDictionary() ?? ImmutableDictionary<int, string>.Empty;
    }
}
