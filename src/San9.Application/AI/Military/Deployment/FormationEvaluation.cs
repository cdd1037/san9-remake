using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Deployment;

internal sealed record FormationPlan(FormationRule Land, FormationRule? Ship, OfficerState[] Members,
    Engagement Mission, CombatKit Kit)
{
    internal (int Land, int? Naval) Pair => (Land.Id, Ship?.Id);
}

internal readonly record struct AssaultPower(long Troops, long Breach, long Counter)
{
    // Either route to victory suffices. A faster breach saves only part of the
    // investment, since we must still win the field battle and occupy the post.
    internal long Score => Math.Max(Troops, Breach) - Counter / 2;
    internal long GarrisonDemand(uint soldiers) => Breach <= Troops ? soldiers :
        soldiers - (long)((Int128)soldiers * (Breach - Troops) / (5 * (Int128)Breach));
}

internal sealed class FormationEvaluation(CorpsForces forces, SiegeAssessment sieges)
{
    private CombatStrength Strength(FormationPlan plan, SettlementState source, uint soldiers) =>
        new(Math.Min(soldiers, forces.FormationCapacity(plan.Pair)), source.Morale,
            plan.Members.Max(p => forces.Ability(p).Leadership), 1, 10);

    internal long Field(FormationPlan plan, SettlementState source, uint soldiers, int approachDays)
    {
        var formation = plan.Land;
        var profile = formation.Combat!;
        // An escort has no designated opponent and must still contribute at the fort.
        if (plan.Mission.Enemy is not { } enemy || forces.Rules.EffectiveFormation(enemy) is not { Combat: not null } opponent)
            return 20L * (profile.AgainstUnits + (long)profile.Defense) + 5L * profile.AgainstGarrison + plan.Kit.MartialDamage;

        var army = Strength(plan, source, soldiers);
        var victim = sieges.FieldStrength(enemy);
        long Exchange(FormationRule own, FormationRule other)
        {
            long damage = CombatMath.TroopDamage(army, victim, own.Combat!, other.Combat!, false, 0);
            // While siege engines are still approaching, closing from both sides
            // buys a share of the turn to weaken them before they can hit home.
            long speed = own.MovementBudget;
            long early = damage * approachDays / MilitaryCriteria.ReinforcementWindow * speed / (speed + other.MovementBudget);
            return damage + early - CombatMath.TroopDamage(victim, army, other.Combat!, own.Combat!, false, 0);
        }

        // Intercept a moving ship with a ship, but compare the land formations
        // for the ensuing contact ashore as well.
        long score = plan.Mission.Water && plan.Ship is { Combat: not null } ship && enemy.FormationId is int land &&
            forces.Rules.Formations[land] is { Combat: not null } ashore
            ? (Exchange(ship, opponent) + Exchange(formation, ashore)) / 2
            : Exchange(formation, opponent);
        score += plan.Kit.MartialDamage;
        if (plan.Mission.Water || !DuelRules.CanParticipate(enemy, forces.Rules)) return score;

        var front = new Front();
        foreach (var (id, position) in enemy.MemberPositions)
        {
            if (forces.GetOfficer(id) is not { IsServing: true } officer || officer.OwnerId != enemy.OwnerId) continue;
            if (officer.EquippedTacticId is int tactic &&
                forces.Rules.Tactics.TryGetValue(tactic, out var t) && t.Effect == TacticEffect.Martial &&
                t.Category is int category && formation.MartialTacticVulnerabilities.Contains(category)) score -= 40;
            if (position.Rank == BattleRank.Front && !forces.Rules.IsFixedFormation(opponent.Id))
                front.Add(officer, forces.Ability(officer).War);
        }
        if (front.Defender == 0) return score;
        var own = new Front();
        foreach (var officer in plan.Members)
            if (plan.Kit.Positions[officer.Id].Rank == BattleRank.Front)
                own.Add(officer, forces.Ability(officer).War);
        return score + own.Advantage(formation, front) - front.Advantage(opponent, own);
    }

    private struct Front
    {
        internal int Defender;
        private int count;
        private int challenger;
        private int personality;
        private int id;

        internal void Add(OfficerState officer, int war)
        {
            count++;
            if (officer.Injury == 0) Defender = Math.Max(Defender, war);
            if (!DuelRules.CanInitiate(officer) || war < challenger || war == challenger && officer.Id >= id) return;
            challenger = war;
            personality = officer.Personality;
            id = officer.Id;
        }

        internal readonly long Advantage(FormationRule formation, Front enemy)
        {
            if (challenger == 0 || enemy.Defender == 0 || !DuelRules.WillChallenge(challenger, personality, enemy.Defender)) return 0;
            return DuelRules.TriggerChance(formation, count) * Math.Clamp(challenger - enemy.Defender, -10, 20);
        }
    }

    internal AssaultPower Assault(FormationPlan plan, SettlementState source, SettlementState target,
        uint soldiers, long relief, WorldPosition approach)
    {
        var formation = plan.Mission.Water ? plan.Ship! : plan.Land;
        var offense = formation.Combat!;
        var army = Strength(plan, source, soldiers);
        var fort = forces.Rules.Place(target);
        var defense = sieges.GarrisonStrength(target) with
            { Soldiers = (uint)Math.Clamp(target.Soldiers + relief, 0, uint.MaxValue) };
        var attack = formation.Attack!;
        long damage = defense.Soldiers > 0 && fort.Combat is not null
            ? CombatMath.TroopDamage(army, defense, offense, fort.Combat, true, target.Durability,
                increaseDurabilityDefense: forces.Companion.IncreaseDurabilityDefense)
            : 20L * offense.AgainstGarrison;
        damage += plan.Kit.MartialDamage;

        // Price a wall hit by the same fraction of remaining defenders. Distant artillery
        // cannot finish the last point until it closes, even when the wall is nearly gone.
        bool ranged = CombatMath.StopsAtRange(formation, target);
        int walls = attack.DamagesWalls
            ? CombatMath.DurabilityDamage(army.Soldiers, army.Leadership, offense.AgainstWalls, target.Durability) : 0;
        long breach = (long)walls * defense.Soldiers / Math.Max(1, target.Durability);
        if (ranged) breach = breach * 3 / 4;
        long counter = ranged && attack.Range > forces.Rules.FacilityAttackRange(target, approach, forces.World.Settlements)
            ? 0 : sieges.Counterfire(target, army, offense);
        return new(damage, breach, counter);
    }
}
