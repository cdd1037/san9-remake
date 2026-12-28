using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private const int MaxRewardsToRecoverLoss = 2;

    private bool ConfiscatableCaptive(OfficerState person) => DetainedAtPost(person) && person.LoyaltyTo(Owner) <= 60 &&
        (person.OwnerId is not int origin || !World.Forces.Any(f => f.Id == origin && !f.IsEliminated) || Relation(origin) / 20 <= 0);

    private ConfiscateTreasureCommand? ConfiscateTreasure()
    {
        if (Ruler is not { } ruler) return null;
        var holdings = World.Treasures.ToLookup(t => t.HolderId);
        var holders = World.Officers.Where(p => !p.IsDormant && p.Id != ruler.Id &&
            !(p.BloodlineId is int family && family == ruler.BloodlineId) && holdings[p.Id].Count() >= 2).ToArray();
        ConfiscateTreasureCommand Take(TreasureState item) =>
            Command((id, f, seq) => new ConfiscateTreasureCommand(id, f, seq, item.Id));

        foreach (var captive in holders.Where(ConfiscatableCaptive).OrderByDescending(p => p.Loyalty))
        {
            var legal = holdings[captive.Id].Select(Take).Where(Legal).ToArray();
            if (legal.Length == 0) continue;
            // Captives retain their first-holder rule and random choice.
            var pool = legal.Where(c => !treasureRules.Items[c.TreasureId].FavoredOwnerIds.Contains(captive.Id))
                .OrderByDescending(c => treasureRules.Items[c.TreasureId].LoyaltyBonus).ToArray();
            if (pool.Length == 0) return null;
            int first = pool.Length > 1 ? 1 : 0;
            return pool[first + random.Next(pool.Length - first)];
        }

        var candidates = from holder in holders
            where AppointmentRules.IsSubordinate(holder, Force) && holder.Loyalty is > 0 and <= 50 &&
                !holder.IsCommander && !World.Units.Any(u => u.CommanderId == holder.Id)
            from item in holdings[holder.Id]
            let rule = treasureRules.Items[item.Id]
            where !rule.FavoredOwnerIds.Contains(holder.Id) && !IsLoyaltyGift(rule)
            let after = rule.LoyaltyAfterConfiscation(holder.Loyalty)
            let loss = holder.Loyalty - after
            where after > 0 && loss <= MaxRewardsToRecoverLoss * PersonnelRewardMath.Gain(after, holder.Righteousness)
            where !BenefitsFrom(holder, rule, holdings[holder.Id].Where(t => t.Id != item.Id))
            let direct = BenefitsFrom(ruler, rule, holdings[ruler.Id])
            where direct || GrantCandidates(ruler, holdings, item).Any()
            orderby loss, direct descending, after descending, holder.Id, item.Id
            select Take(item);
        return candidates.FirstOrDefault(Legal);
    }

    private bool BenefitsFrom(OfficerState person, TreasureRule item, IEnumerable<TreasureState> otherItems) =>
        AbilityFit(Ability(person), item.AbilityBonuses, treasureRules.HeldBonuses(otherItems, person.Id)) > 0 ||
        item.EscapeMount && !otherItems.Any(t => treasureRules.Items[t.Id].EscapeMount) ||
        item.TacticId is int tactic && !TacticAvailability.HasForMembers(tactic, [person], Force, otherItems, treasureRules);
}
