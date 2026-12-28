using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed record OfficeCandidate(OfficerState Person, OfficerAbilities Rating, long ServiceYears, bool NeedsCommand)
{
    internal const int MinimumLeadership = 60;
    private const int CivilSpecializationMargin = 5;

    internal long Special => (long)Rating.Leadership + Rating.Intelligence;
    internal long? Military => Rating.Leadership >= MinimumLeadership ? Rating.Leadership : null;
    internal long? Civil => Math.Max(Rating.Intelligence, Rating.Politics) >= 70
        ? (long)Rating.Intelligence + Rating.Politics : null;
    internal long? PreferredCivil => !NeedsCommand &&
        (Military is null || Civil > 2L * Rating.Leadership + 2 * CivilSpecializationMargin) ? Civil : null;
}

internal readonly record struct OfficeChange(int OfficerId, OfficeDefinition? Office)
{
    internal int Salary => Office?.Salary ?? 1;
}

/// <summary>One pass over the vacancies. Each candidate and each office can be selected once.</summary>
internal sealed class OfficeAllocation(OfficeCandidate[] candidates, IReadOnlyDictionary<int, int> limits)
{
    private const int IncumbentAdvantage = 5;
    private readonly HashSet<int> remaining = candidates.Select(c => c.Person.Id).ToHashSet();
    private readonly HashSet<int> occupied = [];
    private readonly List<OfficeChange> changes = [];

    internal IReadOnlyList<OfficeChange> Assign(OfficeDefinition[] slots, IEnumerable<OfficerState> serving)
    {
        var reserved = AppointmentRules.ReservedOffices(serving, remaining).ToHashSet();
        var open = reserved.Count == 0 ? slots : slots.Where(o => !reserved.Contains(o.Id)).ToArray();
        var civil = open.Where(o => !o.FillBeforeOrdinaryOffices && o.AppointmentGroup == OfficeAppointmentGroup.Civil).ToArray();
        Fill(open.Where(o => o.FillBeforeOrdinaryOffices), c => c.Special);
        Fill(civil, c => c.PreferredCivil);
        Fill(open.Where(o => !o.FillBeforeOrdinaryOffices && o.AppointmentGroup == OfficeAppointmentGroup.Military), c => c.Military);
        Fill(civil.Where(o => !occupied.Contains(o.Id)), c => c.Civil);

        // Leave a legal, unclaimed title in place even if its holder did not qualify for a new appointment.
        if (remaining.Count == 0) return changes;
        var vacant = open.Select(o => o.Id).Where(id => !occupied.Contains(id)).ToHashSet();
        foreach (var candidate in candidates)
        {
            var person = candidate.Person;
            if (remaining.Contains(person.Id) && person.OfficeId is int id && !vacant.Contains(id))
                changes.Add(new(person.Id, null));
        }
        return changes;
    }

    private void Fill(IEnumerable<OfficeDefinition> slots, Func<OfficeCandidate, long?> score)
    {
        foreach (var tier in slots.GroupBy(o => (o.CommandCapacity, o.Salary, o.AbilityBonuses)))
        {
            if (remaining.Count == 0) return;
            var titles = tier.Select(o => o.Id).ToHashSet();
            var selected = candidates.Where(c => remaining.Contains(c.Person.Id) &&
                    tier.Key.Salary <= limits.GetValueOrDefault(c.Person.Id, int.MaxValue))
                .Select(c => (Candidate: c, Score: score(c), Incumbent: c.Person.OfficeId is int id && titles.Contains(id)))
                .Where(c => c.Score.HasValue)
                .OrderByDescending(c => c.Score + (c.Incumbent ? IncumbentAdvantage : 0))
                .ThenByDescending(c => c.Incumbent)
                .ThenByDescending(c => c.Candidate.ServiceYears)
                .ThenByDescending(c => c.Candidate.Person.Loyalty >= 150)
                .Take(titles.Count).ToArray();
            if (selected.Length == 0) continue;

            foreach (var winner in selected)
            {
                remaining.Remove(winner.Candidate.Person.Id);
                if (winner.Incumbent) occupied.Add(winner.Candidate.Person.OfficeId!.Value);
            }
            var vacancies = new Queue<OfficeDefinition>(tier.Where(o => !occupied.Contains(o.Id)));
            foreach (var winner in selected.Where(c => !c.Incumbent))
            {
                var office = vacancies.Dequeue();
                occupied.Add(office.Id);
                changes.Add(new(winner.Candidate.Person.Id, office));
            }
        }
    }
}
