using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

internal sealed partial class TraineeDevelopment
{
    private int ProficiencyLimit => Math.Min(1000, _world.OfficerGrowth.TacticProficiencyCap);

    internal static int Multiplier(int personality, TrainingPolicy policy, int evaluation)
    {
        int bonus = (personality, policy) switch
        {
            (0, TrainingPolicy.Strict) => 10,
            (1 or 2, TrainingPolicy.Balanced or TrainingPolicy.Strict) or
            (3, TrainingPolicy.Strict or TrainingPolicy.Personal) => 5,
            _ => 0
        };
        return evaluation == 4 ? 0 : (evaluation switch { 0 => 150, 1 => 120, 2 => 100, _ => 80 }) + bonus;
    }

    internal static OfficerAbilities Distribute(OfficerAbilities teacher, int budget)
    {
        int sum = Total(teacher);
        if (sum == 0) return default;
        int Share(int value) => (int)((long)value * budget / sum);
        var gains = new OfficerAbilities(Share(teacher.War), Share(teacher.Intelligence),
            Share(teacher.Politics), Share(teacher.Leadership));
        if (Total(gains) == budget) return gains;
        // A remainder rounds up all four entries, even those that divided exactly.
        return new(gains.War + 1, gains.Intelligence + 1, gains.Politics + 1, gains.Leadership + 1);
    }

    private void IncreaseAbility(int index, int amount)
    {
        int next = Math.Min(Get(_student.Caps, index), Get(_student.Abilities, index) + amount);
        _rolls.Abilities = Set(_student.Abilities, index, next);
        _student = _student with { Abilities = _rolls.Abilities };
    }

    private void IncreaseProficiency(int category, int amount)
    {
        if (_student.Proficiencies[category] >= ProficiencyLimit) return;
        int next = (int)Math.Min(ProficiencyLimit, (long)_student.Proficiencies[category] + amount);
        _student = _student with { Proficiencies = _student.Proficiencies.SetItem(category, next) };
    }

    private void Grow()
    {
        var mentor = Mentor;
        var teacher = mentor.BaseAbilities;
        int basis = 3;
        for (int i = 0; i < 4; i++) basis += Math.Max(1, Get(teacher, i) / 24);
        int range = Math.Max(1, 26 - basis + Math.Max(0, 11 - basis));
        int multiplier = Multiplier(_student.Personality, _student.Policy, _student.Evaluation);
        var gains = Distribute(teacher, basis + multiplier * _rolls.Draw(range) / 100);
        for (int i = 0; i < 4; i++) IncreaseAbility(i, Get(gains, i));

        if (_student.Evaluation == 4) return;
        int count = (_student.Evaluation < 2 ? 3 : 2) +
            (_student.Policy switch { TrainingPolicy.Strict => -1, TrainingPolicy.Personal => 1, _ => 0 });
        List<int> preferred = [], fallback = [];
        for (int category = 0; category < 9; category++)
        {
            if (_student.Proficiencies[category] >= ProficiencyLimit) continue;
            if (PreferredCategory(_student, mentor, _rules, category)) preferred.Add(category);
            else fallback.Add(category);
        }

        for (int remaining = count; remaining > 0; remaining--)
        {
            bool isFallback = preferred.Count == 0;
            var candidates = isFallback ? fallback : preferred;
            if (candidates.Count == 0) break;
            int pick = candidates.Count > remaining
                ? TrainingRolls.Running(_world, "training-proficiency", candidates.Count) : 0;
            int category = candidates[pick];
            candidates.RemoveAt(pick);
            int pair = category < 6 ? teacher.Leadership + teacher.War : teacher.Intelligence + teacher.Politics;
            int gain = (50 - (int)Math.Sqrt(_student.Proficiencies[category])) * (pair / 2 + _rolls.Draw(20)) / 100;
            if (_student.MasteredCategories.Contains(category)) gain = gain * 3 / 2;
            if (isFallback) gain /= 2;
            IncreaseProficiency(category, gain);
            // Retain only the best practice result until the next turn's report, including a leave of absence.
            if (_student.Remaining == 6 && gain > (_student.MidpointPractice?.Gain ?? -1))
                _student = _student with { MidpointPractice = new(category, gain, _student.Policy) };
        }
    }

    internal static bool PreferredCategory(TraineeState student, OfficerState mentor, TraineeRules rules, int category)
    {
        if (mentor.Personality == 0) return true;
        var group = rules.Lessons.Where(t => t.Category == category);
        if (mentor.Personality == 1) return !group.Any(t => student.LearnedTactics.Contains(t.Id));
        if (student.LearnedTactics.Contains(group.Last().Id)) return false;
        return mentor.Personality == 2 ? student.MasteredCategories.Contains(category) :
            group.Any(t => student.LearnedTactics.Contains(t.Id) || mentor.LearnedTactics.Contains(t.Id));
    }
}
