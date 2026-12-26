using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Deployment;

internal readonly record struct CombatKit(ImmutableDictionary<int, FormationPosition> Positions,
    Dictionary<int, int?> Tactics, long MartialDamage);

internal sealed class CombatLoadout(CorpsForces forces, TacticSelection selection)
{
    private const int MartialCategories = 4;

    internal FormationPlan Prepare(OfficerState[] members, FormationRule land, FormationRule? ship, Engagement mission) =>
        new(land, ship, members, mission, Equip(members, land, ship, mission));

    // A different speed, footprint or policy can change the last cell of the actual route.
    internal CombatKit AtContact(FormationPlan plan, bool water) =>
        water == plan.Mission.Water ? plan.Kit :
            Equip(plan.Members, plan.Land, plan.Ship, plan.Mission with { Water = water });

    private CombatKit Equip(OfficerState[] members, FormationRule land, FormationRule? ship, Engagement mission)
    {
        var environment = mission.EnvironmentFor(forces.Rules, land, ship);
        // Reserve an attack for the officer giving up the least support. Everyone
        // else can still choose another attack, a counter or healing.
        int attacker = -1, gain = int.MinValue;
        TacticChoice bestAttack = default;
        if (mission.Main)
            foreach (var person in members)
            {
                var (preferred, attack) = selection.Options(person, environment, mission, members.Length);
                if (!attack.Active) continue;
                int delta = attack.Value - preferred.Value;
                if (delta < gain || delta == gain && attack.Value <= bestAttack.Value) continue;
                (attacker, gain, bestAttack) = (person.Id, delta, attack);
            }

        var choices = new Dictionary<int, int?>(members.Length);
        int covered = bestAttack.Coverage;
        int ready = 0;
        bool canChain = false;
        for (int i = 0; i < members.Length; i++)
        {
            var person = members[i];
            var choice = person.Id == attacker ? bestAttack :
                selection.Options(person, environment, mission, members.Length, covered, canChain).Preferred;
            choices.Add(person.Id, choice.Tactic?.Id);
            covered |= choice.Coverage;
            if (!choice.Active) continue;
            ready |= 1 << i;
            if (mission.Enemy is not null && !mission.Water && choice.Tactic?.Effect == TacticEffect.Martial) canChain = true;
        }
        var positions = Positions(members, land, ready, mission);
        long damage = FitMartialTactics(members, choices, environment, positions, mission, ready);
        return new(positions, choices, damage);
    }

    internal ImmutableDictionary<int, FormationPosition> Positions(OfficerState[] members, FormationRule formation,
        int ready = 0, Engagement mission = default)
    {
        var result = ImmutableDictionary.CreateBuilder<int, FormationPosition>();
        int slots = formation.Positions.IsEmpty ? formation.OfficerCapacity : formation.Positions.Length;
        int strongest = 0;
        foreach (var person in members)
            if (person.Injury == 0) strongest = Math.Max(strongest, forces.Ability(person).War);
        bool avoid = strongest == 0 || !DuelRules.WillChallenge(strongest, 0, mission.FrontWar) ||
            mission.FrontWar == 0 && ready == 0;
        bool guard = mission.Field;
        for (int i = 0; i < slots && result.Count < members.Length; i++)
        {
            var slot = formation.Positions.IsEmpty
                ? new FormationPosition(i, (BattleRank)Math.Min(2, i / 2)) : formation.Positions[i];
            bool front = slot.Rank == BattleRank.Front;
            if (front && avoid && slots - i > members.Length - result.Count) continue;
            // Field duty reserves the first occupied front slot for the best healthy
            // defender. Other front slots trade duel strength against the 5:4
            // allocation advantage of a front attacker over a middle attacker.
            int pick = -1;
            (bool Healthy, long Value, int War) best = default;
            for (int j = 0; j < members.Length; j++)
            {
                var person = members[j];
                if (result.ContainsKey(person.Id)) continue;
                int war = forces.Ability(person).War;
                bool attacks = (ready & (1 << j)) != 0;
                long value = front ? guard ? war : DuelStrike.Score(war) * (attacks ? 5 : 4) : attacks ? 1 : 0;
                var key = (person.Injury == 0, value, war);
                if (pick >= 0 && key.CompareTo(best) <= 0) continue;
                (pick, best) = (j, key);
            }
            result.Add(members[pick].Id, slot);
            if (front) guard = false;
        }
        return result.ToImmutable();
    }

    private readonly record struct MartialOption(int? Id, Int128 Value)
    {
        public bool Beats(MartialOption other, int? preferred) => Id is not null && (other.Id is null ||
            Value > other.Value || Value == other.Value && (Id == preferred || other.Id != preferred && Id < other.Id));
    }

    private long FitMartialTactics(OfficerState[] members, Dictionary<int, int?> choices, TacticEnvironment environment,
        ImmutableDictionary<int, FormationPosition> positions, Engagement mission, int ready)
    {
        // At most five officers and four martial families. Never enumerate team combinations.
        Span<MartialOption> options = stackalloc MartialOption[members.Length * MartialCategories];
        Span<int> selected = stackalloc int[members.Length];
        options.Clear();
        selected.Fill(-1);
        var companion = forces.Companion;
        var formation = environment.Primary;
        Span<(BattleRank Rank, int Id, int Index)> order = stackalloc (BattleRank, int, int)[members.Length];
        int n = 0;
        for (int i = 0; i < members.Length; i++)
        {
            var person = members[i];
            int? previous = choices[person.Id];
            // Only unassigned slots use the secondary environment. They never enter
            // the primary activation order or the set of potential link partners.
            bool reserve = previous is null;
            var battle = reserve ? environment.LandFallback : formation;
            if (battle is null) continue;
            var rank = battle.TravelMode == TravelMode.Water
                ? MilitaryRulebook.NavalRank(battle, positions, person.Id) : positions[person.Id].Rank;
            bool active = (ready & (1 << i)) != 0;
            if (active) order[n++] = (rank, person.Id, i);
            if (previous is int id && forces.Rules.Tactics[id].Effect != TacticEffect.Martial) continue;
            var row = options.Slice(i * MartialCategories, MartialCategories);
            bool allowLandAttack = reserve || !mission.Field;
            bool fitsTarget = false;
            foreach (var tactic in selection.Tactics(person))
            {
                if (tactic is not { Effect: TacticEffect.Martial, Category: 0 or 1 or 2 or 3 }) continue;
                // An escort fights in the field even though its march order names a settlement.
                bool usable = !reserve && forces.Rules.ResolveAttackTactic(tactic, battle, companion, mission.Position,
                    !mission.Field) is not null;
                if (!usable && (!allowLandAttack || fitsTarget || tactic.TargetTerrain == TacticTargetTerrain.Water ||
                    !forces.Rules.SupportsTactic(tactic, battle, companion))) continue;
                if (usable && !fitsTarget)
                {
                    fitsTarget = true;
                    row.Clear();
                }
                int category = tactic.Category.Value;
                var value = selection.MartialValue(person, tactic, battle, mission, rank, members.Length, reserve);
                var option = new MartialOption(tactic.Id, value);
                if (option.Beats(row[category], previous)) row[category] = option;
            }

            int best = BestMartialCategory(row, previous);
            if (best < 0) continue;
            choices[person.Id] = row[best].Id;
            if (active) selected[i] = best;
        }

        // One refinement in team order. Use the partner's current choice, never a discarded
        // pre-formation tactic or a melee fallback that cannot participate in this attack.
        if (formation.Tactics is null) return 0;
        int multiplier = forces.Rules.TacticLinkMultiplier(formation, companion);
        bool historical = forces.World.Simulation.NewGame.Mode == GameMode.Historical;
        Span<int> links = stackalloc int[MartialCategories];
        for (int i = 0; i < members.Length; i++)
        {
            if (selected[i] < 0) continue;
            var row = options.Slice(i * MartialCategories, MartialCategories);
            if (members.Length == 1) continue;
            links.Clear();
            for (int j = 0; j < members.Length; j++)
            {
                int category = selected[j];
                if (i == j || category < 0 || row[category].Value == 0 || links[category] >= 50) continue;
                links[category] += Math.Clamp(forces.Rules.LinkRules.Chance(members[i], members[j], multiplier, historical), 0, 100);
            }
            // Linked members do half damage. Cap the preference at 25% of the individual estimate.
            for (int c = 0; c < row.Length; c++)
                row[c] = row[c] with { Value = row[c].Value * (200 + Math.Min(50, links[c])) / 200 };
            int best = BestMartialCategory(row, row[selected[i]].Id);
            selected[i] = best;
            choices[members[i].Id] = row[best].Id;
        }

        // Combat offers one primary activation in rank and id order. Give later
        // officers only the probability left by earlier rolls. Link bonuses above
        // already account for a partner joining another officer's attack.
        order[..n].Sort();
        Int128 total = 0;
        int remaining = 10000;
        foreach (var (rank, id, i) in order[..n])
        {
            if (selected[i] >= 0)
            {
                long war = EconomyMath.ExecutedAbility(forces.Ability(members[i]).War);
                total += options[i * MartialCategories + selected[i]].Value * Math.Max(70L, war + 45L) * remaining / 10000;
            }
            int chance = selection.Allocation(members[i], forces.Rules.Tactics[choices[id]!.Value], formation, rank, members.Length);
            remaining = remaining * (100 - chance) / 100;
        }
        return (long)(total * formation.Tactics.OpportunityChance / 10_000_000_000);
    }

    private static int BestMartialCategory(ReadOnlySpan<MartialOption> options, int? preferred)
    {
        int best = -1;
        for (int i = 0; i < options.Length; i++)
            if (options[i].Beats(best < 0 ? default : options[best], preferred)) best = i;
        return best;
    }
}
