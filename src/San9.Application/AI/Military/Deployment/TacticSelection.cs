using System.Collections.Immutable;
using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Deployment;

internal enum CombatRole { Assault, Escort, Intercept, Occupy }

internal readonly record struct TacticEnvironment(FormationRule Primary, FormationRule? LandFallback);

internal readonly record struct Engagement(CombatRole Role, WorldPosition Position, TacticDefense Defense, UnitState? Enemy = null,
    bool Water = false, bool CounterTrap = false, bool CounterConfusion = false, int FrontWar = 0,
    int ArrivalMorale = 0)
{
    internal bool Field => Role is CombatRole.Intercept or CombatRole.Escort;
    internal bool Main => Role == CombatRole.Assault;

    // Contact terrain and target terrain can differ at the shore.
    internal TacticEnvironment EnvironmentFor(MilitaryRulebook rules, FormationRule land, FormationRule? ship)
    {
        bool planForField = Main || Water || (Enemy is not null && rules.Map.IsWater(Position));
        return new(Water && ship is not null ? ship : land, planForField ? land : null);
    }
}

internal readonly record struct TacticChoice(TacticRule? Tactic, int Value, bool Active, int Coverage);

// One observation per target, shared by all candidate formations and their deputies.
internal sealed class TacticDefense(uint soldiers, int morale, FormationRule? formation = null)
{
    internal uint Soldiers => soldiers;
    internal int Morale => morale;
    internal FormationRule? Formation => formation;
    internal int Intelligence;
    internal readonly int[] Skills = new int[9];
    internal int Learned;
    internal int Equipped;
}

internal sealed class TacticSelection(CorpsForces forces, GarrisonIntel garrisons)
{
    private readonly Dictionary<int, ImmutableDictionary<int, TacticSource>> skills = [];
    private readonly Dictionary<int, TacticRule[]> choices = [];
    private readonly Dictionary<int, Engagement> forts = [];

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Holdings) forts.Clear();
        if (!changes.Officers && !changes.Owner && !changes.Treasures && !changes.Forces) return;
        skills.Clear();
        choices.Clear();
    }

    internal ImmutableDictionary<int, TacticSource> Skills(OfficerState person)
    {
        if (!skills.TryGetValue(person.Id, out var available))
        {
            var owner = person.OwnerId == forces.Owner ? forces.Force : forces.World.Forces.FirstOrDefault(f => f.Id == person.OwnerId);
            skills[person.Id] = available = TacticAvailability.ForOfficer(person, owner, forces.World.Treasures, forces.Treasures);
        }
        return available;
    }

    internal bool HasTactic(OfficerState[] members, int required)
    {
        foreach (var officer in members)
            if (Skills(officer).ContainsKey(required)) return true;
        return false;
    }

    internal TacticRule[] Tactics(OfficerState person)
    {
        if (!choices.TryGetValue(person.Id, out var all))
            choices[person.Id] = all = Skills(person).Keys.Select(id => forces.Rules.Tactics.GetValueOrDefault(id))
                .OfType<TacticRule>().Where(t => t.Selectable && t.Category is 0 or 1 or 2 or 3 or 6 or 7 or 8)
                .OrderBy(t => t.Id).ToArray();
        return all;
    }

    internal bool CanAttackOnLand(TacticRule tactic, FormationRule formation) =>
        tactic is { Effect: TacticEffect.Martial, Category: 0 or 1 or 2 or 3, TargetTerrain: not TacticTargetTerrain.Water } &&
        forces.Rules.SupportsTactic(tactic, formation, forces.Companion);

    internal int? MarchTactic(OfficerState person)
    {
        var all = Tactics(person);
        if (all.FirstOrDefault(t => t.Effect == TacticEffect.Inspire) is { } inspire) return inspire.Id;
        return all.OrderBy(t => t.Category == 6)
            .ThenByDescending(t => person.TacticProficiencies[t.Category!.Value])
            .ThenByDescending(t => t.Power).ThenBy(t => t.Id).FirstOrDefault()?.Id;
    }

    private TacticRule? Observe(OfficerState person, TacticDefense defense)
    {
        defense.Intelligence = Math.Max(defense.Intelligence, forces.Ability(person).Intelligence);
        for (int i = 0; i < defense.Skills.Length; i++)
            defense.Skills[i] = Math.Max(defense.Skills[i], person.TacticProficiencies[i]);
        if (forces.Companion.AdjustIntelligenceTacticSuccess)
            foreach (int id in Skills(person).Keys)
                if (forces.Rules.Tactics.TryGetValue(id, out var known)) defense.Learned |= 1 << (int)known.Effect;
        if (person.EquippedTacticId is not int equipped || !Skills(person).ContainsKey(equipped) ||
            !forces.Rules.Tactics.TryGetValue(equipped, out var tactic)) return null;
        defense.Equipped |= 1 << (int)tactic.Effect;
        return tactic;
    }

    internal Engagement Against(SettlementState target)
    {
        if (forts.TryGetValue(target.Id, out var known)) return known;
        var defense = new TacticDefense(target.Soldiers, target.Morale);
        foreach (var person in garrisons.Residents(target)) Observe(person, defense);
        return forts[target.Id] = new(CombatRole.Assault, forces.Rules.Place(target).Position, defense);
    }

    internal Engagement Against(UnitState target)
    {
        var defense = new TacticDefense(target.Soldiers, target.Morale, forces.Rules.EffectiveFormation(target));
        bool trap = false, confusion = false;
        int frontWar = 0;
        bool duels = DuelRules.CanParticipate(target, forces.Rules) && !forces.Rules.IsFixedFormation(target.FormationId!.Value);
        foreach (var (id, position) in target.MemberPositions)
        {
            if (forces.GetOfficer(id) is not { IsServing: true } person || person.OwnerId != target.OwnerId) continue;
            var tactic = Observe(person, defense);
            // Injury stops an active threat, but not a passive defense.
            if (person.Injury > 0) continue;
            if (duels && position.Rank == BattleRank.Front) frontWar = Math.Max(frontWar, forces.Ability(person).War);
            trap |= tactic?.Effect is TacticEffect.TrapSelection or TacticEffect.Trap;
            confusion |= tactic?.Effect is TacticEffect.Confusion or TacticEffect.Defection or TacticEffect.Illusion or TacticEffect.TrapSelection;
        }
        return new(CombatRole.Intercept, target.Position, defense, target, CounterTrap: trap, CounterConfusion: confusion,
            FrontWar: frontWar);
    }

    internal int Allocation(OfficerState officer, TacticRule tactic, FormationRule formation, BattleRank rank, int count)
    {
        bool martial = tactic.Effect == TacticEffect.Martial;
        bool favored = martial && formation.Tactics?.FavoredCategories.Contains(tactic.Category!.Value) == true;
        var companion = forces.Companion;
        int? ability = companion.AbilitiesAffectTacticAllocation
            ? martial ? forces.Ability(officer).Leadership : forces.Ability(officer).Intelligence : null;
        return Math.Min(100, TacticMath.AllocationChance(rank, count, favored, ability, companion.TacticAllocation));
    }

    // Price dual use once, before the formation score consumes the chosen tactics.
    private Int128 WithEscortBonus(Int128 value, TacticRule tactic, FormationRule formation, Engagement mission) =>
        mission.Role == CombatRole.Escort && mission.Defense.Soldiers > 0 &&
        forces.Rules.ResolveAttackTactic(tactic, formation, forces.Companion, mission.Position, facility: true) is not null
            ? value + value / 4 : value;

    // The same estimate prices a deputy's options, the formation and the eventual loadout.
    // Keep full precision for close comparisons and custom high-power tactics.
    internal Int128 MartialValue(OfficerState officer, TacticRule tactic, FormationRule formation,
        Engagement mission, BattleRank rank, int count, bool landEncounter = false)
    {
        int category = tactic.Category!.Value;
        int chance = Allocation(officer, tactic, formation, rank, count);
        int proficiency = officer.TacticProficiencies[category];
        bool vulnerable = mission.Enemy?.FormationId is int land &&
            (landEncounter ? forces.Rules.Formations[land] : forces.Rules.Formation(mission.Enemy))
                .MartialTacticVulnerabilities.Contains(category);
        int resistance = TacticMath.MartialResistanceChance(proficiency, mission.Defense.Skills[category]);
        // A vulnerability overrides resistance. Otherwise a resisted activation deals one tenth.
        int effect = vulnerable ? 1500 : 1000 - 9 * resistance;
        var value = (Int128)TacticMath.MartialPowerNumerator(tactic.Power, proficiency) * chance *
            (100 + TacticMath.MartialDoubleChance(proficiency)) * effect / 100;
        return landEncounter ? value : WithEscortBonus(value, tactic, formation, mission);
    }

    private int? IntelligenceValue(OfficerState person, TacticRule equipped, TacticRule attack, FormationRule formation,
        Engagement mission, int count)
    {
        int intelligence = forces.Ability(person).Intelligence;
        var defense = mission.Defense;
        bool confusion = attack.Effect == TacticEffect.Confusion;
        if (confusion && mission.Enemy?.Condition == UnitCondition.HighSpirits ||
            TacticMath.PrimaryCounter(attack.Effect, defense.Formation) is { } counter &&
            (defense.Equipped & (1 << (int)counter)) != 0) return null;
        var learned = attack.Effect == TacticEffect.Trap ? TacticEffect.CounterTrap : TacticEffect.CounterConfusion;
        int success = TacticMath.IntelligenceSuccessChance(intelligence, defense.Intelligence,
            forces.Companion.AdjustIntelligenceTacticSuccess, (defense.Learned & (1 << (int)learned)) != 0);
        if (confusion) success = success * (100 - (defense.Formation?.ConfusionResistanceChance ?? 0)) / 100;
        if (success == 0) return null;
        int category = attack.Category!.Value;
        int skill = person.TacticProficiencies[category];
        int reduction = TacticMath.IntelligenceReductionChance(skill, defense.Skills[category]);
        // Put direct losses on the same scale as martial attacks. Price a turn of
        // confusion or a full morale bar alike, with no credit for excess duration or loss.
        long Impact(int effect) => attack.Effect switch
        {
            TacticEffect.Confusion => 500L * Math.Min(MilitaryCriteria.ReinforcementWindow, TacticMath.ConfusionDays(
                skill, intelligence, effect, forces.Companion.ConfusionPowerAffectsDuration ? attack.Power : null)),
            TacticEffect.Taunt => 50L * TacticMath.TauntMoraleLoss(skill, intelligence, attack.Power, effect, defense.Morale),
            TacticEffect.Defection => TacticMath.Defection(skill, intelligence, attack.Power, effect, defense.Soldiers, mission.Enemy is null),
            TacticEffect.Trap => TacticMath.TrapDamage(skill, intelligence, attack.Power, effect, defense.Soldiers),
            _ => TacticMath.IllusionDamage(skill, intelligence, attack.Power, effect, defense.Soldiers, attack.Effect == TacticEffect.Sorcery)
        };
        long impact = Impact(10) * (100 - reduction);
        if (reduction > 0) impact += Impact(3) * reduction;
        if (impact == 0) return null;
        int chance = Allocation(person, attack, formation, BattleRank.Middle, count);
        var value = WithEscortBonus(impact * success * chance, equipped, formation, mission);
        return (int)Int128.Clamp(value / 25_000_000, 1, 100);
    }

    // Use a middle slot for staffing and task allocation. The actual martial family
    // is resolved once the formation positions and link partners are known.
    internal (TacticChoice Preferred, TacticChoice Attack) Options(OfficerState person, TacticEnvironment environment,
        Engagement mission, int count, int covered = 0, bool canChain = false)
    {
        var formation = environment.Primary;
        var ability = forces.Ability(person);
        var companion = forces.Companion;
        TacticChoice best = default, bestAttack = default;
        foreach (var t in Tactics(person))
        {
            if (!forces.Rules.SupportsTactic(t, formation, companion)) continue;
            var attack = forces.Rules.ResolveAttackTactic(t, formation, companion, mission.Position, mission.Main);
            bool active = attack is not null;
            int coverage = t.Effect == TacticEffect.Martial ? 0 : 1 << (int)t.Effect;
            bool duplicate = (covered & coverage) != 0;
            int value;
            if (active && t.Effect == TacticEffect.Martial)
            {
                var power = MartialValue(person, t, formation, mission, BattleRank.Middle, count);
                value = (int)Int128.Min(100, power * (ability.War + 45L) / 2_500_000_000L);
            }
            else if (active)
            {
                if (IntelligenceValue(person, t, attack!, formation, mission, count) is not int merit) continue;
                value = duplicate ? merit / 2 : merit;
                if (canChain && !duplicate && attack!.Effect == TacticEffect.Confusion &&
                    mission.Enemy?.Condition is UnitCondition.Normal or UnitCondition.NoFormation or UnitCondition.Disguised)
                    value = Math.Min(100, value + value / 4);
            }
            else if (t.Effect is TacticEffect.CounterTrap or TacticEffect.CounterConfusion)
            {
                if (duplicate) continue;
                bool threat = t.Effect == TacticEffect.CounterTrap ? mission.CounterTrap : mission.CounterConfusion;
                value = threat ? 100 : 0;
            }
            else if (t.Effect is TacticEffect.Heal or TacticEffect.Inspire)
            {
                if (duplicate) continue;
                value = (int)Math.Min(100, (long)ability.Intelligence * t.Power / 20);
                // Inspire can only fire below 80. Leave some value for losses during combat.
                if (t.Effect == TacticEffect.Inspire && mission.ArrivalMorale > 80)
                    value = value * (100 - mission.ArrivalMorale) / 20;
            }
            else continue;
            var choice = new TacticChoice(t, value, active, coverage);
            if (active && (!bestAttack.Active || value > bestAttack.Value)) bestAttack = choice;
            if (best.Tactic is null || value > best.Value || value == best.Value && active && !best.Active) best = choice;
        }
        // Against a fort, keep an unneeded counter only if there is no weapon for the march.
        if (mission.Main && environment.LandFallback is { } land &&
            best is { Value: 0, Tactic.Effect: TacticEffect.CounterTrap or TacticEffect.CounterConfusion })
            foreach (var tactic in Tactics(person))
                if (CanAttackOnLand(tactic, land)) return (default, bestAttack);
        if (person.Injury == 0) return (best, bestAttack);
        // An injured officer can carry a tactic for later. Only passive counters
        // work immediately, so leave healing and active attacks to healthy members.
        if (best.Tactic?.Effect is not (TacticEffect.CounterTrap or TacticEffect.CounterConfusion))
            best = new(best.Tactic, 0, false, 0);
        return (best, default);
    }
}
