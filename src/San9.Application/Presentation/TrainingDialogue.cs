using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Content.Interface.TrainingLine;
using static San9.Application.Presentation.ProgressMessageProducer;

namespace San9.Application.Presentation;

/// <summary>Stage dialogue from committed facts. Neither replay nor repaint performs a training draw.</summary>
internal sealed class TrainingDialogue
{
    private readonly StrategySnapshot _view;
    private readonly WorldMessageContext _context;
    private readonly TextCatalog _texts;
    private readonly DecisionPresentations _content;
    private readonly TraineeIdentity _identity;
    private readonly Dictionary<string, MessageBinding> _values;
    private readonly List<CommandMessage> _messages = [];
    private readonly StableRandom _variation;
    private static readonly TrainingLine[] StudentResults = [StudentOne, StudentTwo, StudentThree, StudentFour];
    private static readonly TrainingLine[] MentorResults = [MentorOne, MentorTwo, MentorThree, MentorFour];
    private static readonly string[] Details = ["first", "second", "third", "fourth"];

    private TrainingDialogue(StrategySnapshot view, WorldMessageContext context, TextCatalog texts,
        DecisionPresentations content, int force, TraineeIdentity identity, int? mentor)
    {
        _view = view;
        _context = context;
        _texts = texts;
        _content = content;
        _identity = identity;
        _variation = new(StableRandom.DeriveSeed((ulong)view.World.Revision, $"training:{force}"));
        _values = new()
        {
            ["name"] = new(0, identity.Name),
            ["force"] = Force(force),
            ["ruler"] = Person(view.World.Forces.Single(f => f.Id == force).LeaderId!.Value)
        };
        if (mentor is int id) _values["mentor"] = Person(id);
    }

    private CommandMessage Render(TrainingLine line, params string[] details)
    {
        var definition = _content.Shared[TrainingMessages.Key(line)];
        for (int i = 0; i < details.Length; i++) _values[Details[i]] = new(0, details[i]);
        bool student = definition.Speaker == "student";
        var entry = Produce(student ? definition with { Speaker = null } : definition, _context, _texts, _values,
            count => (int)(_variation.NextUInt64() % (ulong)count));
        return entry with
        {
            Speaker = student ? new(_identity.Name, null) { PortraitRole = _identity.PortraitKey }
                : entry.SpeakerId is int id ? _context.Speaker(id) : null
        };
    }

    private void Say(params TrainingLine[] lines)
    {
        foreach (var line in lines) _messages.Add(Render(line));
    }

    internal static IReadOnlyList<CommandMessage> Introduction(StrategySnapshot view, WorldMessageContext context,
        TextCatalog texts, DecisionPresentations content, int force, TrainingPrompt prompt)
    {
        if (prompt.Choice == TrainingChoice.Policy || content.Shared.Count == 0) return [];
        var t = view.World.Simulation.Trainees[force];
        var scene = new TrainingDialogue(view, context, texts, content, force, t.Identity, t.MentorId);
        if (prompt.Choice == TrainingChoice.Lesson)
            scene.Say(Meanwhile, Consult, Consider);
        else if (t.Stage == TraineeStage.Waiting)
        {
            scene._values["discoverer"] = Person(t.IntroducerId);
            scene.Say(Arrival, Audience, Recommend, Assessment);
            scene.Ratings(t, true);
            if (view.Rules.Personnel.Training!.Lessons.All(l => t.LearnedTactics.Contains(l.Id) &&
                t.Proficiencies[l.Category!.Value] >= l.TrainingRequirement)) scene.Say(Expertise);
            scene.Say(Plan);
        }
        else if (prompt.ChangingEvent is 6 or 8)
            scene.Event(prompt.ChangingEvent.Value, t);
        else scene.Say(Missing);
        return scene._messages;
    }

    internal static IReadOnlyList<CommandMessage> Feedback(StrategySnapshot before, StrategySnapshot after,
        WorldMessageContext context, TextCatalog texts, DecisionPresentations content, TraineeEvent fact)
    {
        // Introductions belong to the pending decision, including an approved change of teacher.
        if (content.Shared.Count == 0 || fact.Notice == TrainingNotice.Discovered ||
            fact is { Notice: TrainingNotice.Event, EventId: 6 or 8 }) return [];
        var scene = new TrainingDialogue(after, context.ForWorld(after.World).AtOccurrence(fact.Clock),
            texts, content, fact.ForceId, fact.Identity, fact.MentorId);
        var student = after.World.Simulation.Trainees.GetValueOrDefault(fact.ForceId);
        var previous = before.World.Simulation.Trainees.GetValueOrDefault(fact.ForceId);
        switch (fact.Notice)
        {
            case TrainingNotice.Started or TrainingNotice.ChangedMentor:
                scene.Say(Appoint, Accept);
                break;
            case TrainingNotice.Event when fact.EventId is 25 or 26 or 27:
                scene.Teach(fact, before.World.Officers.Single(o => o.Id == fact.MentorId));
                break;
            case TrainingNotice.Event when fact.EventId is int code:
                scene.Event(code, student ?? previous!);
                break;
            case TrainingNotice.Returned:
                if (after.World.Officers.Any(o => o.Id == fact.MentorId && o.IsServing && o.OwnerId == fact.ForceId))
                    scene.Say(fact.EventId switch
                    {
                        9 => [ReturnRunaway, WelcomeBack, BackFromFlight],
                        11 => [ReturnHome, WelcomeHome, BackFromHome],
                        _ => [ReturnJourney, WelcomeTraveler, BackFromJourney]
                    });
                else scene.Result($"{fact.Identity.Name}已回营。");
                break;
            case TrainingNotice.Lost:
                scene.Say(fact.EventId switch { 9 => LostRunaway, 11 => LostHome, 12 => LostJourney, _ => Lost });
                break;
            case TrainingNotice.Midpoint:
                scene.Midpoint(student!, fact.Practice);
                break;
            case TrainingNotice.Completed:
                if (student is not null)
                    scene.Graduation(student.Current, student.Policy, student.Proficiencies, student.LearnedTactics);
                else
                {
                    var graduate = after.World.Simulation.Graduates.Single(p => p.Value.ForceId == fact.ForceId &&
                        p.Value.Date == fact.Clock && p.Value.Identity == fact.Identity);
                    var officer = after.World.Officers.Single(o => o.Id == graduate.Key);
                    var final = previous! with { Abilities = graduate.Value.Final };
                    scene.Graduation(final.Current, graduate.Value.Policy, graduate.Value.Proficiencies, officer.LearnedTactics);
                }
                break;
            case TrainingNotice.Promoted:
                scene.Say(Promote);
                break;
        }
        return scene._messages;
    }

    private void Result(string text) => _messages.Add(new(new("training.report", _view.World.Clock,
        MessageMarkup.Escape(text)), null, null));

    private void Event(int code, TraineeState t)
    {
        Say(Meanwhile);
        switch (code)
        {
            case 1: Say(Zeal, Admire); break;
            case 2: Say(Distracted, Longing); break;
            case 3:
                Say(Challenge, Dispute);
                if (t.Evaluation == 0) Say(Prove, Independent);
                else Say(Harsh, Hurt);
                break;
            case 4: Say(Sick, Recuperate); break;
            case 5: Say(Potential, Extend, Agree); break;
            case 6: Say(Request, Question, Explain, Allow); break;
            case 7: Say(Request, Question, Explain, Refuse, Reconsider); break;
            case 8: Say(Resign, Retain, Insist, Release); break;
            case 9: Say(Quit, Calm, Complain, Leave, Runaway); break;
            case 10: Say(Quit, Calm, Complain, Relent); break;
            case 11: Say(Family, Permit, Promise, Home); break;
            case 12: Say(Travel, Protest, Reason, Dissuade, Plead, Consent, Journey); break;
            case 13: Say(Travel, Protest, Reason, Dissuade, Remind, Stay); break;
            case 14:
                Say(Accuse, Defend, Angry);
                int war = _view.World.Officers.Single(o => o.Id == t.MentorId).BaseAbilities.War;
                if (t.Current.War > 2 * war) Say(Struck, Resist);
                else if (t.Current.War < war) Say(Pain, Punish, Disappointed);
                else Say(Warn, Reflect);
                break;
            case 15: Say(Understand, Gratified); break;
            case 16: Say(Confused, Impatient); break;
            case 17: Say(Encourage, Resolve); break;
            case 18: Say(Scold, Apology, Rebuke); break;
            case 19: Say(Closer, Humble); break;
            case 20: Say(Doubt, Reassure, Discouraged); break;
            case 21: Say(Repeat, Persevere); break;
            case 22: Say(Demand, Dejected); break;
            case 23: Say(Tired, Rest); break;
            case 24: Say(Check, Recovered); break;
            default: throw new InvalidDataException($"Unknown training event {code}.");
        }
    }

    private void ShowLesson(TraineeEvent fact, int index, string name)
    {
        int position = _view.Rules.Personnel.Training!.Catalog.Curriculum.IndexOf(fact.Learned[index]);
        var demo = _content.TrainingDemonstrations[position];
        if (demo.Illustration is { } role)
            _messages.Add(Render(index == 0 ? Grasp : GraspAnother, name) with { IllustrationRole = role });
        else
            _messages.Add(new(new("training.demonstration", fact.Clock, MessageMarkup.Escape(name)), null, null)
                { MotionFrames = demo.Frames });
    }

    private void Teach(TraineeEvent fact, OfficerState mentor)
    {
        string Name(int id) => _view.Information.Tactics.Single(t => t.Id == id).Name;
        if (fact.EventId is 26 or 27)
        {
            int id = fact.Learned.Single();
            string tactic = Name(id);
            Say(Meanwhile);
            if (fact.EventId == 26)
            {
                ShowLesson(fact, 0, tactic);
                _messages.Add(Render(Insight, tactic));
                Say(Praise);
                if (!fact.MentorLearned.IsEmpty) _messages.Add(Render(Together, tactic));
            }
            else
            {
                _messages.Add(Render(Demonstrate, tactic));
                Say(Obey);
                ShowLesson(fact, 0, tactic);
                _messages.Add(Render(Approve, tactic));
                Say(Thanks);
            }
            _messages.Add(Render(fact.MentorLearned.IsEmpty ? InsightNotice : JointInsight, tactic));
            return;
        }

        Say(Begin, Show);
        if (fact.FailedTacticId is int failed)
        {
            string target = Name(failed);
            bool known = mentor.LearnedTactics.Contains(failed);
            if (fact.TeachingFailed)
            {
                Say(known ? FailTeaching : FailTeachingDiscovery);
                _messages.Add(Render(known ? Reflection : SelfDoubt, target));
            }
            else if (known) Say(FailStudy, Examine);
            else Say(FailDiscovery, Comfort);
            _messages.Add(Render(Failed, target));
            return;
        }

        var learned = fact.Learned.Select(Name).ToArray();
        for (int i = 0; i < learned.Length; i++) ShowLesson(fact, i, learned[i]);
        if (mentor.LearnedTactics.Contains(fact.Learned[0])) Say(Success, Satisfied);
        else Say(Discovery, Impressed);
        if (fact.Learned.Length == 1)
        {
            _messages.Add(Render(fact.MentorLearned.IsEmpty ? Learned : Both, learned[0]));
            return;
        }
        _messages.Add(Render(StudentResults[learned.Length - 1], learned));
        if (!fact.MentorLearned.IsEmpty)
            _messages.Add(Render(MentorResults[fact.MentorLearned.Length - 1], fact.MentorLearned.Select(Name).ToArray()));
    }

    private void Ratings(TraineeState t, bool introduction)
    {
        var title = Render(introduction ? AbilityTitle : ProgressTitle);
        var columns = Render(introduction ? AbilityColumns : ProgressColumns);
        var lines = new List<string> { title.Message.BbCode, columns.Message.BbCode };
        foreach (var row in TrainingPresentation.Ratings(t))
            lines.Add(Render(introduction ? AbilityRow : ProgressRow, row.Ability, row.Assessment, row.Potential).Message.BbCode);
        _messages.Add(title with { RequiresAcknowledgement = true, Message = title.Message with { BbCode = string.Join("\n", lines) } });
    }

    private void Midpoint(TraineeState t, TrainingPractice? practice)
    {
        Say(Report);
        Ratings(t, false);
        if (practice is not null)
        {
            int threshold = practice.Policy == TrainingPolicy.Personal ? 120 : 80;
            var comment = practice.Gain switch { >= 150 => Excellent, 0 => Poor, _ => practice.Gain > threshold ? Steady : Slight };
            _messages.Add(Render(comment, OfficerCatalog.TacticCategories[practice.Category]));
        }
        Say(t.Evaluation switch { 0 => Confident, 1 => Continue, 2 => Moderate, 3 => CatchUp, _ => Frustrated }, Expect);
    }

    private void Graduation(OfficerAbilities final, TrainingPolicy policy, IReadOnlyList<int> proficiency,
        IReadOnlySet<int> tactics)
    {
        Say(Finished, Complete);
        var abilities = TrainingPresentation.Abilities;
        var strengths = abilities.Where(a => a.Read(final) >= 80).Select(a => a.Name).ToArray();
        _messages.Add(Render(strengths.Length switch
        {
            0 => Average, 1 => OneStrength, 2 => TwoStrengths, 3 => ThreeStrengths,
            _ => abilities.All(a => a.Read(final) >= 90) ? Exceptional : Versatile
        }, strengths));

        var groups = _view.Rules.Personnel.Training!.Lessons.GroupBy(l => l.Category!.Value)
            .Where(g => (g.Key switch { < 4 => final.War, < 6 => final.Leadership, _ => final.Intelligence }) >= 80)
            .ToArray();
        var mastery = groups.Where(g => g.All(l => tactics.Contains(l.Id)) &&
            proficiency[g.Key] >= g.Last().TrainingRequirement * 2 / 3).ToArray();
        var trained = groups.Where(g => tactics.Contains(g.Last().Id) &&
            proficiency[g.Key] >= g.Last().TrainingRequirement / 2).ToArray();
        if (mastery.Length >= 2 || trained.Length >= 2)
        {
            var pool = (mastery.Length >= 2 ? mastery : trained).Select(g => OfficerCatalog.TacticCategories[g.Key]).ToList();
            int first = (int)(_variation.NextUInt64() % (ulong)pool.Count);
            string a = pool[first];
            pool.RemoveAt(first);
            string b = pool[(int)(_variation.NextUInt64() % (ulong)pool.Count)];
            _messages.Add(Render(mastery.Length >= 2 ? Mastery : TwoTactics, a, b));
        }
        else
        {
            int total = proficiency.Sum();
            Say(policy == TrainingPolicy.Personal && total <= 300 ? FewTactics :
                policy != TrainingPolicy.Personal && total <= 150 ? LessPractice : Diligent);
        }
        Say(Ask, Gratitude, Farewell);
    }
}
