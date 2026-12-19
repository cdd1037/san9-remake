using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Deployment;

internal sealed class TacticSelection(CorpsForces forces, AiRandom random)
{
    private readonly Dictionary<int, ImmutableDictionary<int, TacticSource>> skills = [];
    private const int MartialCategories = 4;

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Officers || changes.Owner || changes.Treasures || changes.Forces) skills.Clear();
    }

    private ImmutableDictionary<int, TacticSource> Skills(OfficerState person)
    {
        if (!skills.TryGetValue(person.Id, out var available))
            skills[person.Id] = available = TacticAvailability.ForOfficer(person, forces.Force, forces.World.Treasures, forces.Treasures);
        return available;
    }

    internal bool HasTactic(OfficerState[] members, int required)
    {
        foreach (var officer in members)
            if (Skills(officer).ContainsKey(required)) return true;
        return false;
    }

    private TacticRule[] Tactics(OfficerState person)
    {
        var available = Skills(person);
        return forces.Rules.Tactics.Values.Where(t => t.Selectable && t.Category is 0 or 1 or 2 or 3 or 6 or 7 or 8 &&
            available.ContainsKey(t.Id)).OrderBy(t => t.Id).ToArray();
    }

    private TacticRule? Draw(IEnumerable<TacticRule> source)
    {
        var all = source.ToArray(); return all.Length == 0 ? null : all[random.Next(all.Length)];
    }

    internal int? Tactic(OfficerState person, List<int> assigned, UnitState? target, bool slow, bool deployment, bool fallback, bool harbor)
    {
        var all = Tactics(person);
        TacticRule? Effect(TacticEffect effect) => all.FirstOrDefault(t => t.Effect == effect);
        bool Assigned(TacticEffect effect) => assigned.Any(id => forces.Rules.Tactics[id].Effect == effect);
        bool Equipped(params TacticEffect[] effects) => target is not null &&
            forces.World.Officers.Any(p => p.UnitId == target.Id &&
                p.EquippedTacticId is int id && forces.Rules.Tactics.TryGetValue(id, out var tactic) && effects.Contains(tactic.Effect));
        if (fallback)
        {
            if (Effect(TacticEffect.Inspire) is { } inspire) return inspire.Id;
            var categories = new[] { 0, 1, 2, 3, 7, 8 }.Where(c => all.Any(t => t.Category == c))
                .OrderByDescending(c => person.TacticProficiencies[c]).ToArray();
            return categories.Length > 0 ? all.Where(t => t.Category == categories[0]).OrderByDescending(t => t.Id).First().Id : Draw(all)?.Id;
        }
        var rare = all.Where(t => t.Effect is TacticEffect.Sorcery or TacticEffect.Illusion or TacticEffect.Heal).ToArray();
        if (rare.Length > 0) return Draw(rare)!.Id;
        int chance = 2 * (forces.Ability(person).Intelligence - forces.Ability(person).War);
        var ordinary = all.Where(t => t.Effect is TacticEffect.Martial or TacticEffect.Illusion or TacticEffect.Heal or TacticEffect.Sorcery).ToArray();
        if (deployment)
        {
            if (Effect(TacticEffect.CounterTrap) is { } trap && !Assigned(TacticEffect.CounterTrap) &&
                Equipped(TacticEffect.TrapSelection, TacticEffect.Trap) &&
                (slow || ordinary.Length == 0 || random.Percent(chance))) return trap.Id;
            if (Effect(TacticEffect.CounterConfusion) is { } counter && !Assigned(TacticEffect.CounterConfusion) &&
                Equipped(TacticEffect.Confusion, TacticEffect.Defection, TacticEffect.Illusion, TacticEffect.TrapSelection) &&
                (slow || ordinary.Length == 0 || random.Percent(chance))) return counter.Id;
            var strategic = new[] { TacticEffect.TrapSelection, TacticEffect.Defection, TacticEffect.Confusion, TacticEffect.Taunt }
                .Select(Effect).OfType<TacticRule>().ToArray();
            if (strategic.Length > 0 && (ordinary.Length == 0 || random.Percent(chance) || slow)) return strategic[0].Id;
            if (ordinary.Length > 0) return ordinary.OrderByDescending(t => t.Power)
                .ThenByDescending(t => person.TacticProficiencies[t.Category!.Value]).First().Id;
            return Draw(all.Where(t => t.Effect == TacticEffect.Inspire ||
                t.Effect is TacticEffect.CounterConfusion or TacticEffect.CounterTrap && !Assigned(t.Effect)))?.Id;
        }
        if (slow && harbor)
        {
            foreach (var effect in new[] { TacticEffect.CounterTrap, TacticEffect.CounterConfusion, TacticEffect.Defection,
                TacticEffect.Confusion, TacticEffect.TrapSelection, TacticEffect.Taunt })
                if (Effect(effect) is { } special &&
                    (effect is not (TacticEffect.CounterTrap or TacticEffect.CounterConfusion) || !Assigned(effect))) return special.Id;
        }
        var ranged = all.Where(t => t.Category is 2 or 3 && t.Effect == TacticEffect.Martial).ToArray();
        var strategicRandom = all.Where(t => t.Effect is TacticEffect.Confusion or TacticEffect.Defection ||
            t.Effect == TacticEffect.CounterConfusion && !Assigned(t.Effect)).ToArray();
        if (strategicRandom.Length > 0 && (ranged.Length == 0 || random.Percent(chance)))
            return Draw(strategicRandom)!.Id;
        if (ranged.Length > 0) return ranged.OrderByDescending(t => t.Power).First().Id;
        var subset = all.Where(t => t.Effect is TacticEffect.TrapSelection or TacticEffect.Taunt or TacticEffect.Inspire ||
            t.Effect == TacticEffect.CounterTrap && !Assigned(t.Effect)).ToArray();
        if (forces.Ability(person).Intelligence > forces.Ability(person).War && subset.Length > 0) return Draw(subset)!.Id;
        var remaining = ordinary.Concat(subset).Concat(all.Where(t => t.Effect == TacticEffect.CounterConfusion && !Assigned(t.Effect))).ToArray();
        if (remaining.Length == 0) return null;
        int maximumPower = remaining.Max(t => t.Power);
        return Draw(remaining.Where(t => t.Power == maximumPower))!.Id;
    }

    private readonly record struct MartialOption(int? Id, Int128 Value)
    {
        public bool Beats(MartialOption other, int? preferred) => Id is not null && (other.Id is null ||
            Value > other.Value || Value == other.Value && (Id == preferred || other.Id != preferred && Id < other.Id));
    }

    internal void FitMartialTactics(OfficerState[] members, Dictionary<int, int?> choices, FormationRule formation,
        ImmutableDictionary<int, FormationPosition> positions, UnitState? target)
    {
        // At most five officers and four martial families. Never enumerate team combinations.
        Span<MartialOption> options = stackalloc MartialOption[members.Length * MartialCategories];
        Span<int> selected = stackalloc int[members.Length];
        options.Clear();
        selected.Fill(-1);
        bool water = target is not null && forces.Rules.Map.IsWater(target.Position);
        var vulnerable = target?.FormationId is not null ? forces.Rules.Formation(target).MartialTacticVulnerabilities : [];
        var companion = forces.Companion;
        for (int i = 0; i < members.Length; i++)
        {
            var person = members[i];
            if (choices[person.Id] is not int previous || forces.Rules.Tactics[previous].Effect != TacticEffect.Martial) continue;
            var rank = formation.TravelMode == TravelMode.Water
                ? MilitaryRulebook.NavalRank(formation, positions, person.Id) : positions[person.Id].Rank;
            int? ability = companion.AbilitiesAffectTacticAllocation ? forces.Ability(person).Leadership : null;
            var row = options.Slice(i * MartialCategories, MartialCategories);
            bool fitsTarget = false;
            foreach (int id in Skills(person).Keys)
            {
                if (!forces.Rules.Tactics.TryGetValue(id, out var tactic) ||
                    tactic is not { Selectable: true, Effect: TacticEffect.Martial, Category: 0 or 1 or 2 or 3 } ||
                    !forces.Rules.SupportsTactic(tactic, formation, companion)) continue;
                bool usable = target is null
                    ? tactic.AffectsFacilities && forces.Rules.TacticContactRange(tactic, formation, companion) is null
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
        int multiplier = forces.Rules.TacticLinkMultiplier(formation, companion);
        bool historical = forces.World.Simulation.NewGame.Mode == GameMode.Historical;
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
                links[category] += Math.Clamp(forces.Rules.LinkRules.Chance(members[i], members[j], multiplier, historical), 0, 100);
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

    private bool Strategist(OfficerState officer)
    {
        if (forces.Ability(officer).Intelligence < 70) return false;
        foreach (int id in Skills(officer).Keys)
            if (forces.Rules.Tactics.TryGetValue(id, out var t) && t.Selectable && t.Effect is TacticEffect.Confusion or
                TacticEffect.Defection or TacticEffect.TrapSelection or TacticEffect.Illusion or TacticEffect.Sorcery or TacticEffect.Heal)
                return true;
        return false;
    }

    private IEnumerable<OfficerState> Companions(OfficerState[] ordered, int future, int slots)
    {
        if (slots <= 0) yield break;
        // Limit the pool even in capitals. Commanders are already reserved in the prefix.
        var pool = ordered.Skip(1 + future).Take(12).ToArray();
        var advisers = pool.Where(Strategist).OrderByDescending(p => forces.Ability(p).Intelligence)
            .ThenBy(p => PersonnelRulebook.AffinityDistance(p, ordered[0])).ToArray();
        int used = 0;
        if (advisers.Length > 0 && !Strategist(ordered[0]))
        {
            yield return advisers[used++];
            if (--slots == 0) yield break;
        }
        foreach (var officer in pool)
        {
            if (advisers.Contains(officer)) continue;
            yield return officer;
            if (--slots == 0) yield break;
        }
        // The next team also needs access to a strategist, even if that leaves a slot empty here.
        for (int i = used + future; i < advisers.Length && slots-- > 0; i++)
            yield return advisers[i];
    }

    internal OfficerState[] AttackPeople(OfficerState[] ordered, bool request, int future = 0, bool coordinated = false)
    {
        if (ordered.Length < 2) return [];
        var selected = new List<OfficerState> { ordered[0] };
        // Preserve a resident and the next commanders before rolling affinity for companions.
        int spare = Math.Max(0, ordered.Length - future - 2);
        // Share spare officers across the remaining teams, rounding up for the
        // current column. Declined companions stay available to later teams.
        int share = coordinated && !forces.Force.IsBarbarian ? (spare + future) / (future + 1) : spare;
        int companions = Math.Min(4, Math.Min((ordered.Length - 1) / 2, share));
        var pool = coordinated ? Companions(ordered, future, companions) : ordered.Skip(1).Take(companions);
        foreach (var p in pool)
            if (random.Percent(request ? forces.Ability(p).War + forces.Ability(p).Leadership :
                Math.Max(0, 100 - PersonnelRulebook.AffinityDistance(p, ordered[0])))) selected.Add(p);
        return selected.ToArray();
    }
}
