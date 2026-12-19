using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Lesson numbers describe curriculum positions. Only learned tactic IDs enter the world.</summary>
internal sealed class TrainingLessons(TraineeRules rules, OfficerState mentor, TraineeState student)
{
    private TacticRule At(int index) => rules.Lessons[index];
    private bool Known(int index) => mentor.LearnedTactics.Contains(At(index).Id);
    internal const int DelegateToMentor = 15;
    private readonly int[] _missing = Enumerable.Range(0, rules.Lessons.Length)
        .Where(i => !student.LearnedTactics.Contains(rules.Lessons[i].Id)).ToArray();
    internal bool Complete => _missing.Length == 0;

    internal IEnumerable<int> Candidates(int lesson)
    {
        if (lesson == 2 && !Enumerable.Range(15, 16).All(Known) ||
            lesson == 3 && !Enumerable.Range(0, 15).All(Known)) return [];
        return _missing.Where(i => lesson switch
        {
            0 => !Known(i),
            1 => Known(i),
            2 => i >= 15,
            3 => i < 15,
            4 => i < 12,
            5 => i is 0 or 3 or 6 or 9 or 12 or 15 or 19 or 23 or 27,
            6 => i is 2 or 5 or 8 or 11 or 14 or 18 or 22 or 26 or 30,
            7 => i < 3,
            8 => i is >= 9 and <= 11,
            9 => i is >= 3 and <= 5,
            10 => i is >= 12 and <= 14,
            11 => i is 19 or 20 or 21 or 24,
            12 => i == 29,
            13 => i is 22 or 23 or 25 or 27 or 28,
            14 => i is 26 or 30,
            _ => false
        });
    }

    internal ImmutableArray<int> Available => [.. Enumerable.Range(0, DelegateToMentor).Where(i => Candidates(i).Any())];

    internal static (ImmutableArray<int> Options, int? Fallback) Menu(ImmutableArray<int> available,
        bool allowDelegation, TrainingRolls rolls)
    {
        var options = allowDelegation && available.Length >= 2 ? available.Add(DelegateToMentor) : available;
        if (options.Length < 3) return ([], null);
        if (options.Length > 4)
        {
            List<int> selected = [];
            void Pick(IEnumerable<int> pool)
            {
                var remaining = pool.Where(x => !selected.Contains(x)).ToArray();
                if (remaining.Length > 0) selected.Add(remaining[rolls.Draw(remaining.Length)]);
            }
            Pick(available.Where(i => i <= 6));
            Pick(available.Where(i => i > 6));
            while (selected.Count < 3) Pick(available);
            Pick(options);
            options = [.. selected];
        }
        // Preselect even without delegation. The fallback must always be a displayed, concrete lesson.
        int concreteCount = options[^1] == DelegateToMentor ? options.Length - 1 : options.Length;
        return (options, options[rolls.Draw(concreteCount)]);
    }

    private int[] Group(int lesson, TrainingRolls rolls)
    {
        List<int> known = [], unknown = [];
        foreach (int position in Candidates(lesson))
            (Known(position) ? known : unknown).Add(position);
        int threshold = 20 - 5 * Math.Min(mentor.Personality, student.Personality);
        bool develop = known.Count == 0 || unknown.Count > 0 && lesson >= 4 && rolls.RepeatedChance(threshold, lesson);
        var pool = develop ? unknown : known;
        int first = pool[rolls.Draw(pool.Count)];
        if (lesson is 5 or 6 or 12 or 14) return [first];
        return [first, .. _missing.Where(i => i != first && At(i).Category == At(first).Category).OrderByDescending(Known)];
    }

    internal readonly record struct Learned(int Position, bool TeachMentor);
    internal readonly record struct StudyResult(IReadOnlyList<Learned> Successes, int? FailedTacticId = null,
        bool TeachingFailed = false)
    {
        internal static StudyResult Single(int position, bool teachMentor) => new([new(position, teachMentor)]);
    }

    internal StudyResult Study(int lesson, TrainingRolls rolls)
    {
        int[] group = Group(lesson, rolls);
        int category = At(group[0]).Category!.Value;
        int Reference(OfficerAbilities a) => category < 6 ? Math.Max(a.War, a.Leadership) : Math.Max(a.Intelligence, a.Politics);
        int teacher = Reference(mentor.BaseAbilities);
        int pupil = Reference(student.Current);
        if (rolls.RepeatedChance(Math.Max(5, (100 - teacher) / 5), lesson))
        {
            // In the group-success path only the first item can be shared, based on the last item's status.
            return new(group.Select((i, n) => new Learned(i, n == 0 && !Known(group[^1]))).ToArray());
        }

        List<Learned> result = [];
        foreach (int index in group)
        {
            int penalty = lesson is >= 2 and <= 4 ? 0 : 10 * result.Count;
            var thresholds = Thresholds(Known(index), At(index).TrainingRequirement, teacher, pupil,
                mentor.TacticProficiencies[category], student.Proficiencies[category], penalty);
            // Both sequences advance even when the instructor fails.
            bool taught = rolls.RepeatedChance(thresholds.Teacher, lesson);
            bool learned = rolls.RepeatedChance(thresholds.Student, 2 * lesson);
            if (!taught || !learned)
            {
                if (result.Count == 0) return new([], At(index).Id, !taught);
                break;
            }
            result.Add(new(index, !Known(index)));
        }
        return new(result);
    }

    internal static (int Teacher, int Student) Thresholds(bool known, int requirement, int teacher, int pupil,
        int teacherProficiency, int studentProficiency, int penalty)
    {
        if (known)
            return (teacher + 2 * (int)Math.Sqrt(Math.Max(200, teacherProficiency)) - penalty,
                pupil + Math.Max(0, (Math.Max(350, studentProficiency) - requirement) / 10) - penalty);
        int Limit(int ability, int proficiency) =>
            Math.Max(10, ability - Math.Max(0, (requirement - Math.Max(200, proficiency)) / 12) - penalty);
        return (Limit(teacher, teacherProficiency), Limit(pupil, studentProficiency));
    }
}
