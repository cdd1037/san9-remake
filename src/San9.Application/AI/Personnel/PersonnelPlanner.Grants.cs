using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private const int MinimumGrantAbility = 70;
    private readonly TreasureRulebook treasureRules = definition.Rules.Treasures;

    private readonly record struct GrantCandidate(OfficerState Person, TreasureRule Item, int Fit);

    private GrantTreasureCommand? GrantTreasure()
    {
        if (Ruler is not { } ruler || ruler.Righteousness <= 5 && ruler.Ambition >= 11) return null;
        var candidates = GrantCandidates(ruler)
            .OrderByDescending(c => c.Item.FavoredOwnerIds.Contains(c.Person.Id))
            .ThenByDescending(c => c.Person.Loyalty <= 90)
            .ThenByDescending(c => Math.Min(100 - c.Person.Loyalty, c.Item.LoyaltyBonus))
            .ThenByDescending(c => c.Fit)
            .ThenBy(c => c.Item.LoyaltyBonus)
            .ThenBy(c => c.Person.Loyalty)
            .ThenBy(c => c.Person.Id).ThenBy(c => c.Item.Id);
        foreach (var candidate in candidates)
        {
            var command = Command((id, f, seq) => new GrantTreasureCommand(id, f, seq, candidate.Item.Id, candidate.Person.Id));
            if (Legal(command)) return command;
        }
        return null;
    }

    private IEnumerable<GrantCandidate> GrantCandidates(OfficerState ruler)
    {
        var holdings = World.Treasures.ToLookup(t => t.HolderId);
        if (holdings[ruler.Id].Count() <= 2) yield break;

        // A retention group can contain both ordinary valuables and a ruler's only escape mount.
        var owned = holdings[ruler.Id].Select(t => treasureRules.Items[t.Id]).ToArray();
        bool spareMount = owned.Count(t => t.EscapeMount) > 1;
        var known = TacticAvailability.ForOfficer(ruler, Force, [], treasureRules);
        var uniqueTactics = owned.Where(t => t.TacticId.HasValue).Select(t => t.TacticId!.Value)
            .CountBy(id => id).Where(pair => pair.Value == 1 && !known.ContainsKey(pair.Key))
            .Select(pair => pair.Key).ToHashSet();

        foreach (var person in Subordinates())
        {
            var held = holdings[person.Id];
            if (person.Loyalty is < 70 or >= 100 || held.Count() >= 5) continue;
            var pool = engine.GetGrantCandidates(ruler.Id, person.Id);
            if (pool.IsEmpty) continue;

            var ability = Ability(person);
            var bonus = treasureRules.HeldBonuses(held, person.Id);
            var tactics = TacticAvailability.ForOfficer(person, Force, held, treasureRules);
            bool canUseMount = spareMount && !held.Any(t => treasureRules.Items[t.Id].EscapeMount);
            foreach (int id in pool)
            {
                var item = treasureRules.Items[id];
                if (item.EscapeMount && !canUseMount) continue;
                int fit = AbilityFit(ability, item.AbilityBonuses, bonus);
                // A secondary tactic cannot compensate for a wasted primary ability bonus.
                if (item.AbilityBonuses != default && fit < MinimumGrantAbility) continue;
                if (item.EscapeMount) fit = Math.Max(fit, Math.Max(ability.War, ability.Leadership));
                if (item.TacticId is int tactic)
                {
                    int skill = tactics.ContainsKey(tactic) ? 0 : TacticFit(ability, tactic);
                    if (uniqueTactics.Contains(tactic) && (ruler.EquippedTacticId == tactic ||
                        skill < MinimumGrantAbility || skill <= TacticFit(Ability(ruler), tactic))) continue;
                    fit = Math.Max(fit, skill);
                }
                if (fit >= MinimumGrantAbility || IsLoyaltyGift(item) && person.Loyalty <= 90)
                    yield return new(person, item, fit);
            }
        }
    }

    private static bool IsLoyaltyGift(TreasureRule item) =>
        item.LoyaltyBonus > 0 && !item.EscapeMount && item.TacticId is null && item.AbilityBonuses == default;

    private static int AbilityFit(OfficerAbilities ability, OfficerAbilities offered, OfficerAbilities held)
    {
        int fit = 0;
        if (offered.War > held.War) fit = Math.Max(fit, ability.War);
        if (offered.Leadership > held.Leadership) fit = Math.Max(fit, ability.Leadership);
        if (offered.Politics > held.Politics) fit = Math.Max(fit, ability.Politics);
        if (offered.Intelligence > held.Intelligence) fit = Math.Max(fit, ability.Intelligence);
        return fit;
    }

    private int TacticFit(OfficerAbilities ability, int tactic) =>
        definition.Rules.Military?.Tactics.GetValueOrDefault(tactic)?.Effect switch
        {
            TacticEffect.Martial => Math.Max(ability.War, ability.Leadership),
            TacticEffect.FormationTechnology or TacticEffect.Construction or TacticEffect.StoneFormation or
                TacticEffect.CounterTrap or TacticEffect.CounterConfusion => ability.Leadership,
            null => 0,
            _ => ability.Intelligence
        };
}
