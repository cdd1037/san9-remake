using System.Collections.Immutable;
using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

internal sealed partial class TraineeDevelopment
{
    private bool TryTeaching()
    {
        if (_student.Evaluation == 4) return false;
        var mentor = Mentor;
        var lessons = new TrainingLessons(_rules, mentor, _student);
        if (lessons.Complete) return false;
        int chance = _student.Policy switch { TrainingPolicy.Strict => 30, TrainingPolicy.Personal => 45, _ => 35 };
        if (_rolls.Chance(chance))
        {
            var (options, fallback) = TrainingLessons.Menu(lessons.Available, mentor.Id != Ruler.Id, _rolls);
            if (!options.IsEmpty) Offer(TrainingChoice.Lesson, options, fallback: fallback);
            return true;
        }

        var joint = lessons.Candidates(0).Where(BasicLesson).ToArray();
        if (joint.Length > 0 && _rolls.Chance(Math.Max(0, (_student.Current.Intelligence - 25) / 3)))
        {
            Reward(26, TrainingLessons.StudyResult.Single(joint[_rolls.Draw(joint.Length)], _rolls.Chance(50)));
            return true;
        }

        var known = lessons.Candidates(1).ToArray();
        int transfer = _student.Policy switch { TrainingPolicy.Strict => 5, TrainingPolicy.Personal => 40, _ => 10 };
        transfer += (_student.Evaluation switch { 0 => 10, 1 => 5, _ => 0 }) + _world.Abilities(mentor).Intelligence / 10;
        if (known.Length == 0 || !_rolls.Chance(transfer)) return false;
        Reward(27, TrainingLessons.StudyResult.Single(known[_rolls.Draw(known.Length)], false));
        return true;
    }

    private void Reward(int code, TrainingLessons.StudyResult result, int? lesson = null)
    {
        var learned = ImmutableArray.CreateBuilder<int>();
        var shared = ImmutableArray.CreateBuilder<int>();
        foreach (var success in result.Successes)
        {
            var tactic = _rules.Lessons[success.Position];
            learned.Add(tactic.Id);
            int category = tactic.Category!.Value;
            int range = Math.Max(2, _student.Proficiencies[category] / 100);
            var (main, secondary) = category switch { < 4 => (1, 0), 4 => (0, 2), 5 => (1, 2), _ => (2, 3) };
            IncreaseAbility(main, 3 + _rolls.Draw(range));
            IncreaseAbility(secondary, 1 + _rolls.Draw(range));
            int gain = tactic.TrainingRequirement / 3 + _rolls.Draw(50);
            IncreaseProficiency(category, gain);
            _student = _student with { LearnedTactics = _student.LearnedTactics.Add(tactic.Id) };

            var mentor = Mentor;
            if (!success.TeachMentor || mentor.LearnedTactics.Contains(tactic.Id)) continue;
            shared.Add(tactic.Id);
            OfficerTacticGrowth.Grant(_world, mentor.Id, tactic.Id, _events);
            int before = mentor.TacticProficiencies[category];
            int after = (int)Math.Min(ProficiencyLimit, (long)before + gain);
            if (after <= before) continue;
            // Share the actual roll without the normal mastery or practice multipliers.
            _world.Replace(Mentor with { TacticProficiencies = mentor.TacticProficiencies.SetItem(category, after) });
            _events.Add(new TacticProficiencyGrownEvent(_world.Clock, mentor.Id, category, before, after));
        }
        _events.Add(Notice(TrainingNotice.Event, code) with
        {
            Learned = learned.ToImmutable(), MentorLearned = shared.ToImmutable(), Lesson = lesson,
            FailedTacticId = result.FailedTacticId, TeachingFailed = result.TeachingFailed
        });
    }
}
