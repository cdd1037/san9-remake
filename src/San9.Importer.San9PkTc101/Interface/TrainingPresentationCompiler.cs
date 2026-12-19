using San9.Content.Interface;
using static San9.Content.Interface.TrainingLine;

namespace San9.Importer.San9PkTc101.Interface;

internal static class TrainingPresentationCompiler
{
    internal static readonly string[] Illustrations = ["training-siege", "training-intellect", "training-plot", "training-strategy"];

    // RE-0149: the lesson player uses the motion archive with its own timing, even for naval tactics.
    internal static TrainingDemonstration[] Demonstrations(Func<int, BattleSprite[]> motion)
    {
        TrainingDemonstration Lesson(int position)
        {
            int effect = position switch
            {
                <= 11 => position, 12 => 14, 13 => 13, 14 => 15, 26 => 17, 30 => 18, _ => -1
            };
            if (effect < 0) return new([], Illustrations[(position - 15) / 4]);
            var frames = motion(effect);
            int duration = 800 / frames.Length;
            return new([
                .. frames.Select((frame, index) => frame with
                {
                    FrameMilliseconds = duration + (index == frames.Length - 1 ? 25 : 0),
                    Sound = index == 0 ? frame.Sound : null
                }),
                .. Enumerable.Range(1, 7).Select(step => frames[^1] with
                    { FrameMilliseconds = 25, Sound = null, Opacity = (255 - 32 * step) / 256f })
            ]);
        }
        return Enumerable.Range(0, 31).Select(Lesson).ToArray();
    }

    internal static void AddTo(Dictionary<string, DecisionMessageDefinition> shared)
    {
        void Add(TrainingLine line, int id, string? speaker, string first = "mentor", string second = "mentor")
        {
            shared.Add(TrainingMessages.Key(line), new($"messages.{id}", new()
            {
                ["person.0"] = first, ["person.1"] = second, ["force.0"] = "force",
                ["string.0"] = "name", ["string.1"] = "first", ["string.2"] = "second",
                ["string.3"] = "third", ["string.4"] = "fourth"
            }, speaker));
        }

        void Biography(TrainingLine line, int id, params (string Slot, string Role)[] bindings) =>
            shared.Add(TrainingMessages.Key(line), new($"messages.{id}", bindings.ToDictionary(b => b.Slot, b => b.Role)));

        Biography(BiographyDiscovery, 12824, ("person.0", "discoverer"));
        Biography(BiographyStudy, 12825, ("person.0", "mentor"), ("string.0", "focus"));
        Biography(BiographyMentorChange, 12826);
        Biography(BiographyConflict, 12827);
        Biography(BiographyDispute, 12828);
        Biography(BiographyRunaway, 12829);
        Biography(BiographyTravel, 12830);
        Biography(BiographyHome, 12831);
        Biography(BiographyIllness, 12832);
        Biography(BiographyService, 12833, ("number.0", "year"), ("string.0", "army"));

        Add(Arrival, 12899, null, "discoverer", "ruler");
        Add(Audience, 12908, "discoverer", "discoverer", "ruler");
        Add(Recommend, 12911, "discoverer", "discoverer", "ruler");
        Add(Expertise, 12917, "discoverer", "discoverer", "ruler");
        Add(Assessment, 12914, "discoverer", "discoverer", "ruler");
        Add(Plan, 12920, "discoverer", "discoverer", "ruler");
        Add(Missing, 12901, null, "ruler", "mentor");
        Add(Appoint, 12625, "ruler", "ruler", "mentor");
        Add(Accept, 12629, "mentor", "mentor", "ruler");
        Add(Understand, 12633, "student");
        Add(Gratified, 12634, "mentor");
        Add(Confused, 12636, "student");
        Add(Impatient, 12637, "mentor");
        Add(Encourage, 12639, "mentor");
        Add(Resolve, 12641, "student");
        Add(Scold, 12642, "mentor");
        Add(Apology, 12644, "student");
        Add(Rebuke, 12645, "mentor");
        Add(Closer, 12647, "mentor");
        Add(Humble, 12649, "student");
        Add(Doubt, 12650, "student");
        Add(Reassure, 12651, "mentor");
        Add(Discouraged, 12653, "student");
        Add(Zeal, 12654, "mentor");
        Add(Admire, 12656, "student");
        Add(Distracted, 12657, "mentor");
        Add(Longing, 12659, "student");
        Add(Challenge, 12660, "mentor");
        Add(Dispute, 12662, "student");
        Add(Prove, 12663, "mentor");
        Add(Independent, 12665, "student");
        Add(Harsh, 12666, "mentor");
        Add(Hurt, 12668, "student");
        Add(Repeat, 12669, "mentor");
        Add(Persevere, 12671, "student");
        Add(Demand, 12672, "mentor");
        Add(Dejected, 12674, "student");
        Add(Tired, 12675, "student");
        Add(Rest, 12676, "mentor");
        Add(Sick, 12678, "student");
        Add(Recuperate, 12679, "mentor");
        Add(Check, 12681, "mentor");
        Add(Recovered, 12683, "student");
        Add(Insight, 12684, "student");
        Add(Praise, 12685, "mentor");
        Add(Together, 12687, "mentor");
        Add(JointInsight, 12689, null);
        Add(InsightNotice, 12690, null);
        Add(Demonstrate, 12691, "mentor");
        Add(Obey, 12693, "student");
        Add(Approve, 12694, "mentor");
        Add(Thanks, 12696, "student");
        Add(Potential, 12697, "mentor");
        Add(Extend, 12699, "mentor");
        Add(Agree, 12701, "student");
        Add(Request, 12702, "student", "mentor", "ruler");
        Add(Question, 12703, "ruler", "ruler", "mentor");
        Add(Explain, 12705, "student");
        Add(Allow, 12706, "ruler", "ruler", "mentor");
        Add(Refuse, 12708, "ruler", "ruler", "mentor");
        Add(Reconsider, 12710, "student");
        Add(Resign, 12711, "mentor");
        Add(Retain, 12712, "ruler", "ruler", "mentor");
        Add(Insist, 12714, "mentor");
        Add(Release, 12715, "ruler", "ruler", "mentor");
        Add(Quit, 12717, "student");
        Add(Calm, 12718, "mentor");
        Add(Complain, 12720, "student");
        Add(Leave, 12721, "student");
        Add(Relent, 12722, "mentor");
        Add(Family, 12724, "student");
        Add(Permit, 12725, "mentor");
        Add(Promise, 12727, "student");
        Add(Travel, 12728, "student");
        Add(Protest, 12729, "mentor");
        Add(Reason, 12731, "student");
        Add(Dissuade, 12732, "mentor");
        Add(Plead, 12734, "student");
        Add(Consent, 12735, "mentor");
        Add(Remind, 12737, "mentor");
        Add(Stay, 12739, "student");
        Add(Accuse, 12740, "mentor");
        Add(Defend, 12742, "student");
        Add(Angry, 12743, "mentor");
        Add(Struck, 12745, "mentor");
        Add(Resist, 12747, "student");
        Add(Pain, 12748, "student");
        Add(Punish, 12749, "mentor");
        Add(Disappointed, 12751, "student");
        Add(Warn, 12752, "mentor");
        Add(Reflect, 12754, "student");
        Add(Report, 12755, "mentor", "mentor", "ruler");
        Add(Excellent, 12760, "mentor");
        Add(Poor, 12763, "mentor");
        Add(Slight, 12766, "mentor");
        Add(Steady, 12769, "mentor");
        Add(Confident, 12772, "student");
        Add(Moderate, 12773, "student");
        Add(CatchUp, 12774, "student");
        Add(Frustrated, 12775, "student");
        Add(Continue, 12776, "student");
        Add(Expect, 12777, "mentor");
        Add(Complete, 12780, "mentor");
        Add(Exceptional, 12783, "mentor");
        Add(Versatile, 12786, "mentor");
        Add(OneStrength, 12789, "mentor");
        Add(TwoStrengths, 12792, "mentor");
        Add(ThreeStrengths, 12795, "mentor");
        Add(Average, 12798, "mentor");
        Add(Mastery, 12801, "mentor");
        Add(TwoTactics, 12804, "mentor");
        Add(FewTactics, 12807, "mentor");
        Add(LessPractice, 12810, "mentor");
        Add(Diligent, 12813, "mentor");
        Add(Ask, 12816, "mentor");
        Add(Gratitude, 12820, "student");
        Add(Farewell, 12822, "ruler", "ruler", "mentor");
        Add(Runaway, 12834, null);
        Add(Home, 12835, null);
        Add(Journey, 12836, null);
        Add(ReturnRunaway, 12837, "student");
        Add(WelcomeBack, 12838, "mentor");
        Add(BackFromFlight, 12840, null);
        Add(ReturnHome, 12841, "student");
        Add(WelcomeHome, 12842, "mentor");
        Add(BackFromHome, 12844, null);
        Add(ReturnJourney, 12845, "student");
        Add(WelcomeTraveler, 12846, "mentor");
        Add(BackFromJourney, 12848, null);
        Add(Meanwhile, 12849, null);
        Add(Consult, 12850, "mentor", "mentor", "ruler");
        Add(Consider, 12854, "ruler", "ruler", "mentor");
        Add(Begin, 12859, "mentor");
        Add(Show, 12863, "mentor");
        Add(Discovery, 12865, "student");
        Add(Success, 12866, "student");
        Add(FailDiscovery, 12867, "student");
        Add(FailStudy, 12868, "student");
        Add(FailTeachingDiscovery, 12869, "student");
        Add(FailTeaching, 12870, "student");
        Add(SelfDoubt, 12879, "mentor");
        Add(Reflection, 12881, "mentor");
        Add(Impressed, 12871, "mentor");
        Add(Satisfied, 12873, "mentor");
        Add(Comfort, 12875, "mentor");
        Add(Examine, 12877, "mentor");
        Add(StudentOne, 12883, null);
        Add(StudentTwo, 12884, null);
        Add(StudentThree, 12885, null);
        Add(StudentFour, 12886, null);
        Add(MentorOne, 12887, null);
        Add(MentorTwo, 12888, null);
        Add(MentorThree, 12889, null);
        Add(MentorFour, 12890, null);
        Add(Both, 12891, null);
        Add(Learned, 12892, null);
        Add(Failed, 12893, null);
        Add(LostRunaway, 12894, null);
        Add(LostHome, 12895, null);
        Add(LostJourney, 12896, null);
        Add(Lost, 12897, null);
        Add(Promote, 12898, null);
        Add(Finished, 12902, null);
        Add(Grasp, 12900, null);
        Add(GraspAnother, 12903, null);
        Add(AbilityTitle, 12613, null);
        Add(AbilityRow, 12614, null);
        Add(AbilityColumns, 12906, null);
        Add(ProgressTitle, 12758, null);
        Add(ProgressRow, 12759, null);
        Add(ProgressColumns, 12907, null);
    }
}
