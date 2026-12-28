using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private IEnumerable<OfficerState> Subordinates() => Own.Where(p => AppointmentRules.IsSubordinate(p, Force));

    private long ServiceYears(OfficerState p) => p.StatusStartYear is int year && year != 0
        ? GameYear.InclusiveYears(year, World.Clock.Year) : 0;

    private AppointAdviserCommand? Adviser()
    {
        var current = World.Officers.FirstOrDefault(p => p.Id == Force.AdviserId);
        var candidate = Subordinates().Where(p => p.Status == OfficerStatus.Serving &&
            p.Loyalty >= 80 && Ability(p).Intelligence >= 80)
            .OrderByDescending(p => Ability(p).Intelligence).ThenByDescending(ServiceYears).FirstOrDefault();
        if (candidate is null || current is not null && Ability(candidate).Intelligence <= Ability(current).Intelligence)
            return null;
        return Command((id, f, seq) => new AppointAdviserCommand(id, f, seq, candidate.Id));
    }

    private IEnumerable<RewardOfficerCommand> Rewards()
    {
        int budget = (int)Math.Clamp(((long)Corps.Treasury.Money - 2000) / AppointmentRules.RewardCost, 0, 20);
        // Rank once, but build each command after the previous submission advances the sequence.
        if (budget == 0) yield break;
        var candidates = Own.Where(p => AppointmentRules.RewardEligibility(p, Force) == CommandRejection.None)
            .OrderByDescending(p => 255L * p.Loyalty + PersonnelRewardMath.Gain(p.Loyalty, p.Righteousness));
        foreach (var person in candidates)
        {
            var reward = Command((id, f, seq) => new RewardOfficerCommand(id, f, seq, person.Id));
            if (!Legal(reward)) continue;
            yield return reward;
            if (--budget == 0) yield break;
        }
    }

    private AssignOfficesCommand? Offices()
    {
        if (Ruler is null) return null;
        var people = Subordinates().ToArray();
        while (people.Length > 0)
        {
            var changes = AllocateOffices(people);
            if (changes.IsEmpty) return null;
            var command = Command((id, f, seq) => new AssignOfficesCommand(id, f, seq, changes));
            var rejection = engine.GetPreparationEligibility(context, command, out var blocked);
            if (rejection == CommandRejection.None) return command;
            if (blocked is not int unit) return null;
            // Keep this unit's current offices and retry the remaining vacancies.
            people = people.Where(p => p.UnitId != unit).ToArray();
        }
        return null;
    }

    private ImmutableArray<OfficeAssignment> AllocateOffices(OfficerState[] people)
    {
        var candidatesById = people.ToDictionary(p => p.Id);
        var remaining = candidatesById.Keys.ToHashSet();
        var available = engine.GetAvailableOffices(Owner).Select(o => o.OfficeId).ToHashSet();
        available.ExceptWith(AppointmentRules.ReservedOffices(Own, remaining));
        var offices = content.Information.Offices.Where(o => available.Contains(o.Id)).OrderByDescending(o => o.GovernorPriority).ToList();
        var assigned = new Dictionary<int, int?>();
        long SeniorityScore(OfficerState p) => ServiceYears(p) + (p.Loyalty >= 150 ? 5 : 0);
        void Fill(IEnumerable<OfficeDefinition> slots, IEnumerable<OfficerState> candidates, Func<OfficerState, bool> eligible)
        {
            var ordered = new Queue<OfficerState>(candidates.Where(p => remaining.Contains(p.Id) && eligible(p)));
            foreach (var office in slots.ToArray())
            {
                if (!ordered.TryDequeue(out var person)) break;
                remaining.Remove(person.Id);
                assigned[person.Id] = office.Id;
                offices.Remove(office);
            }
        }
        Fill(offices.Where(o => o.FillBeforeOrdinaryOffices),
            people.OrderByDescending(p => Ability(p).Leadership + Ability(p).Intelligence + SeniorityScore(p)), _ => true);
        Fill(offices.Where(o => o.AbilityBonuses == default).OrderByDescending(o => o.GovernorPriority),
            people.OrderByDescending(p => Ability(p).Leadership + SeniorityScore(p)), p => Ability(p).Leadership >= 60);
        long payroll = EconomicAccount.Capture(World, corpsId,
            content.Information.Offices.ToDictionary(o => o.Id, o => o.Salary), engine.Companion).SalaryDemand;
        if (Corps.Treasury.Money > payroll)
            Fill(offices.OrderByDescending(o => o.CommandCapacity == 10000 ? o.GovernorPriority : -1).TakeWhile(o => o.CommandCapacity <= 10000),
                people.OrderByDescending(p => Ability(p).Intelligence + Ability(p).Politics + SeniorityScore(p)),
                p => Math.Max(Ability(p).Intelligence, Ability(p).Politics) >= 70);
        var occupied = assigned.Values.OfType<int>().ToHashSet();
        foreach (var person in people.Where(p => remaining.Contains(p.Id) && p.OfficeId is not null))
            if (!available.Contains(person.OfficeId!.Value) || !occupied.Add(person.OfficeId.Value))
                assigned[person.Id] = null;
        return assigned.Where(a => candidatesById[a.Key].OfficeId != a.Value)
            .Select(a => new OfficeAssignment(a.Key, a.Value)).ToImmutableArray();
    }
    private OfficerState? GrantRecipient()
    {
        if (Ruler is not { } ruler || ruler.Righteousness <= 5 && ruler.Ambition >= 11) return null;
        var recipient = Subordinates().Where(p => p.Loyalty is >= 70 and <= 100).MinBy(p => p.Loyalty);
        if (recipient is null || Count(ruler.Id) <= 2 || Count(recipient.Id) > 4) return null;
        return recipient;

        int Count(int id) => World.Treasures.Count(t => t.HolderId == id);
    }

    private GrantTreasureCommand? GrantTreasure(OfficerState recipient)
    {
        var pool = engine.GetGrantCandidates(Ruler!.Id, recipient.Id)
            .Select(item => Command((id, f, seq) => new GrantTreasureCommand(id, f, seq, item, recipient.Id)))
            .Where(Legal).ToArray();
        return pool.Length == 0 ? null : pool[random.Next(pool.Length)];
    }

    private bool ConfiscatableCaptive(OfficerState person) => DetainedAtPost(person) && person.LoyaltyTo(Owner) <= 60 &&
        (person.OwnerId is not int origin || !World.Forces.Any(f => f.Id == origin && !f.IsEliminated) || Relation(origin) / 20 <= 0);

    private ConfiscateTreasureCommand? ConfiscateTreasure()
    {
        var ruler = Ruler;
        var holdings = World.Treasures.ToLookup(t => t.HolderId);
        var candidates = World.Officers.Where(p => !p.IsDormant && p.Id != ruler?.Id &&
                (AppointmentRules.IsSubordinate(p, Force) && p.Loyalty <= 50 || ConfiscatableCaptive(p)) &&
                !(p.BloodlineId is int family && family == ruler?.BloodlineId) && holdings[p.Id].Count() >= 2)
            .OrderByDescending(p => p.OwnerId == Owner ? 255 - p.Loyalty : 255 + p.Loyalty);
        foreach (var holder in candidates)
        {
            var legal = holdings[holder.Id].Select(item => Command((id, f, seq) =>
                new ConfiscateTreasureCommand(id, f, seq, item.Id))).Where(Legal).ToArray();
            if (legal.Length == 0) continue;

            // The first eligible holder consumes the choice even if every item is favored.
            var pool = legal.Select(c => (Command: c, Rule: engine.GetTreasureDefinition(c.TreasureId)!))
                .Where(pair => !pair.Rule.FavoredOwnerIds.Contains(holder.Id))
                .OrderByDescending(pair => pair.Rule.LoyaltyBonus).ToArray();
            if (pool.Length == 0) return null;
            int first = pool.Length > 1 ? 1 : 0;
            return pool[first + random.Next(pool.Length - first)].Command;
        }
        return null;
    }
}
