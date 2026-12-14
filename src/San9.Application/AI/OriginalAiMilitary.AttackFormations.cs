using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int RiskDays = 2 * ReinforcementWindow;
    private const int MinimumSiegePercent = 45;

    private readonly record struct AssaultMix(long Siege, long Field, long SiegeRisk = 0, long FieldRisk = 0)
    {
        internal AssaultMix Add(bool siege, uint soldiers, long risk = 0) => siege
            ? this with { Siege = Siege + soldiers, SiegeRisk = SiegeRisk + risk }
            : this with { Field = Field + soldiers, FieldRisk = FieldRisk + risk };

        internal bool CanEscort(uint soldiers, int days)
        {
            // Leave a small margin below half because entire teams must take the same role.
            int exposure = Math.Min(days, RiskDays);
            long siege = Siege - SiegeRisk * exposure / RiskDays;
            long field = Field - FieldRisk * exposure / RiskDays;
            return siege * 100 >= (siege + field + soldiers) * MinimumSiegePercent;
        }
    }

    // In-flight support counts towards the role balance. Only new departures can synchronize.
    private readonly record struct AssaultWave(AssaultMix Mix, int Span, long ExpectedRelief, int First = int.MaxValue, int Last = 0)
    {
        internal AssaultWave Add(Sortie plan, bool siege) => new(Mix.Add(siege, plan.Command.Soldiers), Span, ExpectedRelief,
            Math.Min(First, plan.Route.Days), Math.Max(Last, plan.Route.Days));

        // Use the checked route to estimate whether the preferred alternative can
        // catch up. Only the subsequent route check can authorize the switch.
        internal bool StillLate(int days, FormationRule current, FormationRule alternative)
        {
            long latest = (long)First + Span;
            return days > latest && (long)days * current.MovementBudget > latest * alternative.MovementBudget;
        }

        internal int Miss(int days) => Span == 0 ? 0 : Math.Max(0, Math.Max(days - First, Last - days) - Span);
    }

    private bool HasRole(int? formation, OriginalAiFormationRole role) =>
        Policy.Formations.TryGetValue(role, out int id) && formation == id;

    private bool Breaching(int? id) => HasRole(id, OriginalAiFormationRole.Elephant) || HasRole(id, OriginalAiFormationRole.Ram);

    private bool IsSiege(int? id) => Breaching(id) || HasRole(id, OriginalAiFormationRole.SiegeTower) ||
        HasRole(id, OriginalAiFormationRole.Catapult);

    // An occupiable site with no garrison falls on contact. Keep the planned troop count and
    // save the second route check for a normal attack if defenders can reach the site first.
    private (int Land, int? Naval)? OccupationPair(OfficerState[] people, FormationRule[] land,
        SettlementState target, Route initial, uint soldiers, long budget)
    {
        bool contested = target.OwnerId is not null || World.Units.Any(u => u.OwnerId != Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target.Id);
        var area = rules.SettlementArea(target);
        bool CanFight(FormationRule f) => f.Combat is not null && rules.CanAttackTarget(f.Attack, area, true);
        var fast = land.Where(f => f.SoldierCapacity >= soldiers && f.MovementBudget > 0 && !IsSiege(f.Id) &&
                (!contested || !HasRole(f.Id, OriginalAiFormationRole.March)) && CanFight(f))
            .MaxBy(f => (f.MovementBudget, -f.DeploymentCost, (long)f.Combat!.AgainstUnits + f.Combat.Defense));
        if (fast is null) return null;
        if (rules.BasicNavalFormationId is null) return (fast.Id, null);
        var ship = AvailableFormations(people, true, budget - fast.DeploymentCost)
            .Where(f => f.SoldierCapacity >= soldiers && rules.ValidFormationPair(fast.Id, f.Id) &&
                (f.Id == rules.BasicNavalFormationId || initial.Water && Policy.NavalPriority.Contains(f.Id)) &&
                (!initial.EndsOnWater || CanFight(f)))
            .MaxBy(f => (f.MovementBudget, -f.DeploymentCost));
        return ship is null ? null : (fast.Id, ship.Id);
    }

    private (FormationRule? Primary, FormationRule? Alternative, FormationRule? Fast) AttackFormations(FormationRule[] land,
        List<int> assigned, SettlementState building, Route route, bool harbor, AssaultWave wave, uint available)
    {
        FormationRule? Role(OriginalAiFormationRole role) => Policy.Formations.TryGetValue(role, out int id)
            ? land.FirstOrDefault(f => f.Id == id) : null;
        var breach = Role(OriginalAiFormationRole.Elephant) ?? Role(OriginalAiFormationRole.Ram) ??
            Role(OriginalAiFormationRole.Catapult);
        if (!route.Obstacle && route.EndsOnWater)
            return (Role(OriginalAiFormationRole.March) ?? land.MaxBy(f => f.MovementBudget), null, null);

        bool breakWall = route.Obstacle;
        if (!breakWall && !(harbor && route.Slow) && breach is not null)
        {
            foreach (var unit in World.Units)
                if (FieldUnit(unit) && unit.HasEnteredDailyCycle && Breaching(unit.FormationId) &&
                    ProjectedOrder(unit) is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == building.Id)
                    breakWall = random.Percent((500 - building.Durability) / 5);
        }

        // A badly damaged wall can be a better objective than a large garrison.
        bool weakWall = building.Durability is > 0 and < 200 && building.Soldiers >= 10000;
        var assault = breakWall ? breach : null;
        if (assault is null && weakWall)
            assault = land.Where(f => IsSiege(f.Id) && f.Combat is { } c && c.AgainstWalls > c.AgainstGarrison)
                .MaxBy(f => f.Combat!.AgainstWalls);
        bool priority = assault is not null;
        bool crossbow = assigned.Any(id => rules.Tactics[id].Category == 3);
        if (assault is null && (crossbow || assigned.Any(id => rules.Tactics[id].Category == 2)))
            assault = Role(OriginalAiFormationRole.SiegeTower) ?? Role(OriginalAiFormationRole.Catapult) ??
                Role(crossbow ? OriginalAiFormationRole.MixedRanged : OriginalAiFormationRole.Mobile);
        assault ??= land.MaxBy(f => f.Combat?.AgainstGarrison ?? 0);

        // A missed arrival window gets a fast alternative. Ordinary escorts only get a
        // bounded speed bonus, scaled to the formations available in this scenario.
        bool Field(FormationRule f) => f.Combat is not null && !IsSiege(f.Id) && !HasRole(f.Id, OriginalAiFormationRole.March);
        int fastest = 0;
        foreach (var f in land)
            if (Field(f)) fastest = Math.Max(fastest, f.MovementBudget);
        long mobility = 2 + Math.Min(4, 4L * route.Days / PreferredDays(building));
        FormationRule? escort = null, fast = null;
        long best = -1, fastScore = -1;
        foreach (var f in land)
        {
            if (!Field(f)) continue;
            long score = (long)f.Combat!.AgainstUnits + f.Combat.Defense +
                mobility * f.MovementBudget / Math.Max(1, fastest);
            foreach (int id in assigned)
                if (rules.Tactics[id] is { Effect: TacticEffect.Martial, Category: int category } tactic &&
                    rules.SupportsTactic(tactic, f, engine.Companion))
                    score += f.Tactics?.FavoredCategories.Contains(category) == true ? 3 : 1;
            if (f.MovementBudget == fastest && score > fastScore)
            {
                fast = f;
                fastScore = score;
            }
            if (score <= best) continue;
            best = score;
            escort = f;
        }
        // With no siege option, switching from one field formation to another cannot
        // restore the siege share. Choose the better escort for the existing siege team.
        // Incoming defenders join the garrison. Cover that increment with siege
        // strength before adding escorts, even if the percentage alone would suffice.
        if (!priority && escort is not null && wave.Mix.Siege > 0 &&
            (!IsSiege(assault?.Id) || wave.Mix.Siege >= wave.ExpectedRelief &&
                wave.Mix.CanEscort(Math.Min(available, escort.SoldierCapacity), route.Days)))
            return (escort, assault, fast);
        return (assault, escort, fast);
    }
}
