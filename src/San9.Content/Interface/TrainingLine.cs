namespace San9.Content.Interface;

/// <summary>Roles in the shared decision library. Source message numbers belong to the importer.</summary>
public enum TrainingLine
{
    Arrival, Audience, Recommend, Expertise, Assessment, Plan,
    Missing, Appoint, Accept, Understand, Gratified, Confused,
    Impatient, Encourage, Resolve, Scold, Apology, Rebuke,
    Closer, Humble, Doubt, Reassure, Discouraged, Zeal,
    Admire, Distracted, Longing, Challenge, Dispute, Prove,
    Independent, Harsh, Hurt, Repeat, Persevere, Demand,
    Dejected, Tired, Rest, Sick, Recuperate, Check,
    Recovered, Insight, Praise, Together, JointInsight, InsightNotice,
    Demonstrate, Obey, Approve, Thanks, Potential, Extend,
    Agree, Request, Question, Explain, Allow, Refuse,
    Reconsider, Resign, Retain, Insist, Release, Quit,
    Calm, Complain, Leave, Relent, Family, Permit,
    Promise, Travel, Protest, Reason, Dissuade, Plead,
    Consent, Remind, Stay, Accuse, Defend, Angry,
    Struck, Resist, Pain, Punish, Disappointed, Warn,
    Reflect, Report, Excellent, Poor, Slight, Steady,
    Confident, Moderate, CatchUp, Frustrated, Continue, Expect,
    Complete, Exceptional, Versatile, OneStrength, TwoStrengths, ThreeStrengths,
    Average, Mastery, TwoTactics, FewTactics, LessPractice, Diligent,
    Ask, Gratitude, Farewell, Runaway, Home, Journey,
    ReturnRunaway, WelcomeBack, BackFromFlight, ReturnHome, WelcomeHome, BackFromHome,
    ReturnJourney, WelcomeTraveler, BackFromJourney, Meanwhile, Consult, Consider,
    Begin, Show, Discovery, Success, FailDiscovery, FailStudy,
    FailTeachingDiscovery, FailTeaching, SelfDoubt, Reflection, Impressed, Satisfied,
    Comfort, Examine, StudentOne, StudentTwo, StudentThree, StudentFour,
    MentorOne, MentorTwo, MentorThree, MentorFour, Both, Learned,
    Failed, LostRunaway, LostHome, LostJourney, Lost, Promote,
    Finished, Grasp, GraspAnother,
    AbilityTitle, AbilityRow, AbilityColumns, ProgressTitle, ProgressRow, ProgressColumns,
    BiographyDiscovery, BiographyStudy, BiographyMentorChange, BiographyConflict, BiographyDispute,
    BiographyRunaway, BiographyTravel, BiographyHome, BiographyIllness, BiographyService,
}

/// <summary>One entry per curriculum position, independent of officer and tactic IDs.</summary>
public sealed record TrainingDemonstration(BattleSprite[] Frames, string? Illustration = null);

public static class TrainingMessages
{
    public static string Key(TrainingLine line) => $"trainee-{line}";

    public static void Validate(CommandPresentation presentation, int lessonCount,
        IReadOnlyDictionary<string, string> illustrations, IEnumerable<Images.ImageAsset> images)
    {
        Validate(presentation.Decisions);
        var demos = presentation.Decisions.TrainingDemonstrations;
        if (demos is null || demos.Length != lessonCount)
            throw new InvalidDataException("Missing training demonstrations. Rebuild shared presentation.");
        var assets = images.Select(image => image.Id).ToHashSet();
        foreach (var demo in demos)
        {
            if (demo?.Frames is null || (demo.Illustration is null) != (demo.Frames.Length > 0))
                throw new InvalidDataException("Expected either a training illustration or a motion sequence.");
            if (demo.Illustration is { } role && (!illustrations.TryGetValue(role, out var asset) || !assets.Contains(asset)))
                throw new InvalidDataException($"Missing training illustration: {role}.");
            foreach (var frame in demo.Frames)
                if (frame is null || !assets.Contains(frame.Asset) || frame.Columns != 1 || frame.FrameMilliseconds <= 0 ||
                    frame.Opacity is not (> 0 and <= 1) || frame.Sound is { } sound && !presentation.Sounds.ContainsKey(sound))
                    throw new InvalidDataException("Invalid training animation frame.");
        }
    }

    public static void Validate(DecisionPresentations decisions)
    {
        foreach (var line in Enum.GetValues<TrainingLine>())
        {
            if (!decisions.Shared.TryGetValue(Key(line), out var message) ||
                message.Speaker is not (null or "mentor" or "discoverer" or "ruler" or "student"))
                throw new InvalidDataException($"Missing or invalid training message: {line}.");
        }
    }
}
