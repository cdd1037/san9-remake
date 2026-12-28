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

    private EconomicAccount PersonnelAccount() => EconomicAccount.Capture(World, corpsId,
        content.Information.Offices.ToDictionary(o => o.Id, o => o.Salary), engine.Companion);

    private enum RewardPriority { Urgent, SecureKey, LowLoyalty, SecureOther, Routine }

    private RewardPriority Priority(OfficerState person, int gain)
    {
        bool key = person.IsCommander || person.Status is OfficerStatus.Governor or OfficerStatus.Strategist ||
            person.UnitId is int unit && World.Units.Any(u => u.Id == unit && u.CommanderId == person.Id) ||
            Maximum(Ability(person)) >= 85;
        bool secured = person.Loyalty + gain >= 100;
        if (person.Loyalty <= 80 || key && person.Loyalty <= 90) return RewardPriority.Urgent;
        if (key && secured) return RewardPriority.SecureKey;
        if (person.Loyalty <= 90) return RewardPriority.LowLoyalty;
        return secured ? RewardPriority.SecureOther : RewardPriority.Routine;
    }

    private IEnumerable<RewardOfficerCommand> Rewards()
    {
        var eligible = Own.Where(p => AppointmentRules.RewardEligibility(p, Force) == CommandRejection.None).ToArray();
        if (eligible.Length == 0) yield break;
        var account = PersonnelAccount();
        int Budget(long reserve) => (int)Math.Clamp((account.Money - reserve) / AppointmentRules.RewardCost, 0, 20);
        int ordinary = Budget(Math.Max(2000, account.SalaryDemand));
        int urgent = Math.Min(ordinary + 2, Budget(account.SalaryDemand + 500));
        if (ordinary == 0 && urgent == 0) yield break;

        // Reserve exceptions are only usable by urgent recipients, never by later tiers.
        var candidates = eligible.Select(p =>
        {
            int gain = PersonnelRewardMath.Gain(p.Loyalty, p.Righteousness);
            return (Person: p, Tier: Priority(p, gain), Gain: gain);
        }).OrderBy(c => c.Tier).ThenBy(c => c.Person.Loyalty).ThenBy(c => c.Person.Righteousness)
            .ThenByDescending(c => c.Gain);
        int used = 0;
        foreach (var candidate in candidates)
        {
            if (used >= ordinary && (candidate.Tier != RewardPriority.Urgent || used >= urgent)) yield break;
            var reward = Command((id, f, seq) => new RewardOfficerCommand(id, f, seq, candidate.Person.Id));
            if (!Legal(reward)) continue;
            yield return reward;
            used++;
        }
    }
}
