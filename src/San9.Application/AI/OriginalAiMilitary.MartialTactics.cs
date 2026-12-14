using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int MartialCategories = 4;
    private readonly record struct MartialOption(int? Id, Int128 Value)
    {
        public bool Beats(MartialOption other, int? preferred) => Id is not null && (other.Id is null ||
            Value > other.Value || Value == other.Value && (Id == preferred || other.Id != preferred && Id < other.Id));
    }

    private void FitMartialTactics(OfficerState[] members, Dictionary<int, int?> choices, FormationRule formation,
        ImmutableDictionary<int, FormationPosition> positions, UnitState? target)
    {
        // At most five officers and four martial families. Never enumerate team combinations.
        Span<MartialOption> options = stackalloc MartialOption[members.Length * MartialCategories];
        Span<int> selected = stackalloc int[members.Length];
        options.Clear();
        selected.Fill(-1);
        bool water = target is not null && rules.Map.IsWater(target.Position);
        var vulnerable = target?.FormationId is not null ? rules.Formation(target).MartialTacticVulnerabilities : [];
        var companion = engine.Companion;
        for (int i = 0; i < members.Length; i++)
        {
            var person = members[i];
            if (choices[person.Id] is not int previous || rules.Tactics[previous].Effect != TacticEffect.Martial) continue;
            var rank = formation.TravelMode == TravelMode.Water
                ? MilitaryRulebook.NavalRank(formation, positions, person.Id) : positions[person.Id].Rank;
            int? ability = companion.AbilitiesAffectTacticAllocation ? Ability(person).Leadership : null;
            var row = options.Slice(i * MartialCategories, MartialCategories);
            bool fitsTarget = false;
            foreach (int id in Skills(person).Keys)
            {
                if (!rules.Tactics.TryGetValue(id, out var tactic) ||
                    tactic is not { Selectable: true, Effect: TacticEffect.Martial, Category: 0 or 1 or 2 or 3 } ||
                    !rules.SupportsTactic(tactic, formation, companion)) continue;
                bool usable = target is null
                    ? tactic.AffectsFacilities && rules.TacticContactRange(tactic, formation, companion) is null
                    : tactic.TargetTerrain == TacticTargetTerrain.Any || water == (tactic.TargetTerrain == TacticTargetTerrain.Water);
                // A field tactic is a fallback only until this officer has a valid siege option.
                if (!usable && (target is not null || fitsTarget || tactic.TargetTerrain == TacticTargetTerrain.Water)) continue;
                if (usable && !fitsTarget)
                {
                    fitsTarget = true;
                    row.Clear();
                }

                int category = tactic.Category.Value;
                int proficiency = person.TacticProficiencies[category];
                bool favored = formation.Tactics?.FavoredCategories.Contains(category) == true;
                int chance = TacticMath.AllocationChance(rank, members.Length, favored, ability, companion.TacticAllocation);
                // War and formation opportunity are common to this officer's choices. Preserve integer
                // precision through the comparison, including for custom high-power tactics.
                Int128 value = (Int128)TacticMath.MartialPowerNumerator(tactic.Power, proficiency) * Math.Min(100, chance) *
                    (100 + TacticMath.MartialDoubleChance(proficiency)) * (vulnerable.Contains(category) ? 15 : 10);
                var option = new MartialOption(id, value);
                if (option.Beats(row[category], previous)) row[category] = option;
            }

            int best = BestMartialCategory(row, previous);
            if (best < 0) continue;
            choices[person.Id] = row[best].Id;
            if (fitsTarget) selected[i] = best;
        }

        // One refinement in team order. Use the partner's current choice, never a discarded
        // pre-formation tactic or a melee fallback that cannot participate in this attack.
        if (formation.Tactics is null || members.Length == 1) return;
        int multiplier = rules.TacticLinkMultiplier(formation, companion);
        bool historical = World.Simulation.NewGame.Mode == GameMode.Historical;
        Span<int> links = stackalloc int[MartialCategories];
        for (int i = 0; i < members.Length; i++)
        {
            if (selected[i] < 0) continue;
            var row = options.Slice(i * MartialCategories, MartialCategories);
            int alternatives = 0;
            foreach (var option in row)
                if (option.Value > 0) alternatives++;
            if (alternatives < 2) continue;
            links.Clear();
            for (int j = 0; j < members.Length; j++)
            {
                int category = selected[j];
                if (i == j || category < 0 || row[category].Value == 0 || links[category] >= 50) continue;
                links[category] += Math.Clamp(rules.LinkRules.Chance(members[i], members[j], multiplier, historical), 0, 100);
            }
            // Linked members do half damage. Cap the preference at 25% of the individual estimate.
            for (int c = 0; c < row.Length; c++)
                row[c] = row[c] with { Value = row[c].Value * (200 + Math.Min(50, links[c])) };
            int best = BestMartialCategory(row, row[selected[i]].Id);
            selected[i] = best;
            choices[members[i].Id] = row[best].Id;
        }
    }

    private static int BestMartialCategory(ReadOnlySpan<MartialOption> options, int? preferred)
    {
        int best = -1;
        for (int i = 0; i < options.Length; i++)
            if (options[i].Beats(best < 0 ? default : options[best], preferred)) best = i;
        return best;
    }
}
