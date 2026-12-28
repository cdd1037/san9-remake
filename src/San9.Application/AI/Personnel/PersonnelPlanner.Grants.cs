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
        if (Ruler is not { } ruler) return null;
        var holdings = World.Treasures.ToLookup(t => t.HolderId);
        return GrantCandidates(ruler, holdings)
            .OrderByDescending(c => c.Item.FavoredOwnerIds.Contains(c.Person.Id))
            .ThenByDescending(c => c.Person.Loyalty <= 90)
            .ThenByDescending(c => Math.Min(100 - c.Person.Loyalty, c.Item.LoyaltyBonus))
            .ThenByDescending(c => c.Fit)
            .ThenBy(c => c.Item.LoyaltyBonus)
            .ThenBy(c => c.Person.Loyalty)
            .ThenBy(c => c.Person.Id).ThenBy(c => c.Item.Id)
            .Select(c => Command((id, f, seq) => new GrantTreasureCommand(id, f, seq, c.Item.Id, c.Person.Id)))
            .FirstOrDefault(Legal);
    }

    private IEnumerable<GrantCandidate> GrantCandidates(OfficerState ruler, ILookup<int?, TreasureState> holdings,
        TreasureState? incoming = null)
    {
        if (ruler.Righteousness <= 5 && ruler.Ambition >= 11) yield break;
        // The low-loyalty donor cannot receive a grant. Only the ruler's inventory changes for this projection.
        var inventory = holdings[ruler.Id];
        if (incoming is not null)
            inventory = inventory.Append(incoming with { Placement = new OfficerTreasurePlacement(ruler.Id) }).ToArray();
        if (inventory.Count() <= 2) yield break;

        // A retention group can contain both ordinary valuables and a ruler's only escape mount.
        var owned = inventory.Select(t => treasureRules.Items[t.Id]).ToArray();
        bool spareMount = owned.Count(t => t.EscapeMount) > 1;
        var known = TacticAvailability.ForOfficer(ruler, Force, [], treasureRules);
        var uniqueTactics = owned.Where(t => t.TacticId.HasValue).Select(t => t.TacticId!.Value)
            .CountBy(id => id).Where(pair => pair.Value == 1 && !known.ContainsKey(pair.Key))
            .Select(pair => pair.Key).ToHashSet();

        foreach (var person in Subordinates())
        {
            var held = holdings[person.Id];
            // A full-loyalty officer can justify keeping spare equipment for later, never an actual grant now.
            if (person.Loyalty < 70 || (incoming is null && person.Loyalty >= 100) || held.Count() >= 5) continue;
            var pool = DiplomacyTreasures.Candidates(inventory, treasureRules, ruler.Id, person.Id);
            if (incoming is not null) pool = pool.Contains(incoming.Id) ? [incoming.Id] : [];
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
