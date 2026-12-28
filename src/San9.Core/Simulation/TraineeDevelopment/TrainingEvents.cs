using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

internal sealed partial class TraineeDevelopment
{
    private bool Strict => _student.Policy == TrainingPolicy.Strict;
    private int DistanceToTeacher => Distance(Mentor.Affinity, _student.Affinity);
    private bool Seen(int code) => _student.History.Contains(code);

    private void Schedule()
    {
        if (_student.Remaining >= 9) return;
        int code = _student.Remaining is 8 or 5 or 2 && _student.History.Length < 3 ? Special() : 0;
        if (code == 0)
        {
            if (TryTeaching()) return;
            code = Ordinary();
        }
        if (code != 0) ApplyEvent(code);
    }

    private int Special()
    {
        int remaining = _student.Remaining;
        var mentor = Mentor;
        var teacher = mentor.BaseAbilities;
        var ruler = Ruler;
        bool later = remaining != 8;
        if (!_student.Extended && remaining == 2 && _rolls.Chance(Math.Max(0, 70 - Total(_student.Current) + Total(_student.Initial))) &&
            Enumerable.Range(0, 4).Count(i => Get(_student.Caps, i) - Get(_student.Current, i) > 10) >= 2)
            return 5;

        if (later && mentor.Id != ruler.Id)
        {
            var current = _world.Abilities(mentor);
            int strongest = Enumerable.Range(0, 4).MaxBy(i => Get(current, i));
            int bestAdvantage = 0;
            bool canRequestChange = false;
            foreach (var candidate in OtherTeachers())
            {
                var other = _world.Abilities(candidate);
                for (int i = 0; i < 4; i++)
                    if (Get(other, i) - Get(current, i) > 10) canRequestChange = true;
                bestAdvantage = Math.Max(bestAdvantage, Get(other, strongest) - Get(current, strongest));
            }
            if (!Seen(6) && !Seen(7) && canRequestChange && _rolls.Chance(2 * (8 - remaining)))
                return _student.History.LastOrDefault() == 14 ||
                    Distance(ruler.Affinity, mentor.Affinity) > Distance(ruler.Affinity, _student.Affinity) &&
                    _rolls.Chance(50) ? 6 : 7;
            if (!Seen(8) && bestAdvantage > 0 && _rolls.Chance(Math.Min(10, 2 * bestAdvantage))) return 8;
        }

        bool canLeave = later && !_student.History.Any(i => i is 9 or 10 or 12 or 13);
        if (canLeave && _student.Evaluation != 4 && _rolls.Chance((Strict ? 10 : 0) + DistanceToTeacher / 7))
            return _rolls.Chance(Distance(ruler.Affinity, _student.Affinity)) ? 9 : 10;
        if (!Seen(11) && _rolls.Chance(10 - remaining)) return 11;
        if (canLeave && _rolls.Chance(10 - remaining))
            return _rolls.Draw(100) >= 5 * _student.Righteousness ? 12 : 13;
        if (!Seen(14) && remaining >= 3 && mentor.Id != ruler.Id && teacher.Intelligence < 70 && teacher.Politics < 70 &&
            mentor.Personality <= 1 && Strict && _student.Evaluation >= 2 && _rolls.Chance(Math.Max(10, DistanceToTeacher / 2)))
            return 14;
        return 0;
    }

    private int Ordinary()
    {
        int evaluation = _student.Evaluation;
        var teacher = Mentor.BaseAbilities;
        var pupil = _student.Current;
        int gap = DistanceToTeacher;
        bool room = _student.History.Length < 3;
        if (evaluation >= 2 && _rolls.Chance((Total(teacher) - Total(pupil)) / 4) &&
            _rolls.Chance(Math.Max(5, (teacher.Intelligence - 70) / 3 + 5))) return 15;
        if (evaluation <= 2 && teacher.War < 30 && _rolls.Chance((50 - teacher.Intelligence) / 3)) return 16;
        if (!Strict && evaluation >= 2 && _rolls.Chance(85 - gap / 8)) return 17;
        if (evaluation <= 2 && _rolls.Chance(Math.Max(1, gap / 7))) return 18;
        if (_student.Ambition > 10 && Enumerable.Range(0, 4).Count(i => Math.Abs(Get(pupil, i) - Get(teacher, i)) < 10) >= 2 &&
            _rolls.Chance(20)) return 19;
        if (_rolls.Chance(Enumerable.Range(0, 4).Sum(i => Math.Max(0, Get(teacher, i) - 85)) / 4) &&
            Enumerable.Range(0, 4).Count(i => Get(teacher, i) - Get(pupil, i) > 40) >= 2) return 20;
        if (room && Mentor.IsFemale != _student.Identity.Female)
        {
            long age = GameYear.InclusiveYears(_student.Identity.BirthYear, _world.Clock.Year);
            int affection = (int)Math.Max(75 - gap, 3 * (35 - age));
            if (!Seen(1) && evaluation != 0 && _rolls.Chance(affection) && _rolls.Chance(25)) return 1;
            if (!Seen(2) && evaluation != 4 && _rolls.Chance(affection) && _rolls.Chance(25)) return 2;
        }
        if (room && !Seen(3) && _student.Remaining > 0 && evaluation is not (0 or 4) &&
            _rolls.Chance(Math.Min(5, (Strict ? 10 : 0) + gap / 7))) return 3;
        if (Strict && evaluation != 0 && _rolls.Chance(10)) return 21;
        if (Strict && evaluation != 4 && _rolls.Chance(10)) return 22;
        if (evaluation <= 1 && _rolls.Chance(10)) return 23;
        if (room && !Seen(4) && evaluation <= 2 && _rolls.Chance(10)) return 4;
        return evaluation >= 2 && _rolls.Chance(10) ? 24 : 0;
    }

    internal static int Evaluate(int current, int code) => code switch
    {
        1 => 0,
        2 => 4,
        4 => 3,
        15 or 17 or 19 or 21 or 24 when current >= 2 => current - 1,
        16 or 18 or 20 or 22 or 23 when current <= 2 => current + 1,
        _ => current
    };

    private void ApplyEvent(int code)
    {
        _student = _student with
        {
            History = code <= 14 ? _student.History.Add(code) : _student.History,
            Evaluation = code == 3 ? (_rolls.Chance(50) ? 0 : 4) : Evaluate(_student.Evaluation, code)
        };
        _events.Add(Notice(TrainingNotice.Event, code));
        switch (code)
        {
            case 5:
                _student = _student with { Remaining = _student.Remaining + 3, Extended = true };
                break;
            case 6 or 8:
                SelectMentor(code);
                break;
            case 9 or 11 or 12:
                _student = _student with { Away = true };
                break;
            case 14:
                var mentor = Mentor;
                if (_student.Current.War > 2 * mentor.BaseAbilities.War && mentor.Injury < 7)
                    _world.Replace(mentor with { Injury = mentor.Injury + 1 });
                else if (mentor.BaseAbilities.War > _student.Current.War && _student.Injury < 7)
                    _student = _student with { Injury = _student.Injury + 1 };
                break;
        }
    }
}
