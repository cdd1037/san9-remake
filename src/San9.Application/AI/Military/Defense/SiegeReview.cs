using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class SiegeReview(CorpsForces forces, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, SiegeAssessment sieges, SettlementState target,
    CombatStrength garrison, AssaultPolicy policy)
{
    private sealed record Column(UnitState Unit, int? FireDay, int LastDay, bool Safe,
        bool Exposed, long Damage, long Walls);

    private readonly Dictionary<int, Column> columns = [];
    private readonly List<(int Id, int Victim, bool AtSiege)> interceptors = [];
    private readonly Dictionary<int, long> fieldLosses = [];

    // Forecast all partners once, but only issue orders to eligible columns of this corps.
    internal void Run(IEnumerable<int> candidates, MilitaryOrders orders, Func<UnitState, int, bool> withdraw)
    {
        ObserveInterceptors();
        foreach (var unit in forces.World.Units)
            if (CanSupport(unit)) columns.Add(unit.Id, Estimate(unit));

        var pending = candidates.Where(columns.ContainsKey).Select(id => columns[id])
            .OrderBy(c => c.FireDay ?? int.MaxValue).ThenBy(c => c.Unit.Soldiers).ThenBy(c => c.Unit.Id).ToList();
        while (orders.More)
        {
            int index = pending.FindIndex(ShouldWithdraw);
            if (index < 0) break;
            var unit = pending[index].Unit;
            pending.RemoveAt(index);
            // Even a previously reviewed column may have lost support. A rejected
            // order consumes its attempt but leaves the column in the fight.
            if (withdraw(unit, target.Id)) columns.Remove(unit.Id);
        }
    }

    private bool CanSupport(UnitState unit) =>
        unit.Condition != UnitCondition.Confused && battlefield.AssaultOrder(unit, target) is not null;

    private void ObserveInterceptors()
    {
        foreach (var enemy in forces.World.Units)
        {
            if (enemy.OwnerId != target.OwnerId || !Active(enemy) || enemy.Condition == UnitCondition.Confused ||
                enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } order ||
                forces.GetUnit(id) is not { } victim || forces.Rules.CombatFormation(enemy) is not { } offense) continue;
            // A sortie at the walls still defends the site if its opponent loses formation or withdraws.
            bool atSiege = victim.ContactTarget is { IsSettlement: true } site && site.Id == target.Id &&
                battlefield.PartnersAgainst(target, victim.OwnerId);
            bool supporting = CanSupport(victim);
            if (!atSiege && !supporting) continue;
            bool engaged = enemy.ContactTarget is { IsSettlement: false } hit && hit.Id == id;
            if (!engaged && !navigation.ArrivesWithin(enemy, order, ReinforcementWindow)) continue;
            interceptors.Add((enemy.Id, id, atSiege));
            if (!supporting) continue;
            long loss = engaged && forces.Rules.CombatFormation(victim) is { } defense
                ? CombatMath.TroopDamage(sieges.FieldStrength(enemy), sieges.FieldStrength(victim), offense, defense, false, 0)
                : 0;
            fieldLosses[id] = fieldLosses.GetValueOrDefault(id) + loss;
        }
    }

    private Column Estimate(UnitState unit)
    {
        bool unanswered = navigation.OrderQuery.IsUnansweredSiege(unit.Id, target.Id);
        bool intercepted = fieldLosses.TryGetValue(unit.Id, out long fieldLoss);
        bool safe = unanswered && !intercepted;

        var rules = forces.Rules;
        Column Approaching(int? day) => new(unit, day, LastDay(unit.Soldiers, fieldLoss, 0, 0), safe, false, 0, 0);
        if (navigation.ApproachDays(unit, target.Id) is not int arrival) return Approaching(null);
        int fire = sieges.FirstFireDays(target, unit, arrival);
        if (fire >= ReinforcementWindow ||
            rules.CombatFormation(unit) is not { } formation || rules.Place(target).Combat is not { } fort ||
            rules.Formation(unit).Attack is not { } attack) return Approaching(fire);

        var army = sieges.FieldStrength(unit);
        var reply = rules.FacilityAttack(target);
        uint counter = unanswered || reply.Attack is null || target.ConfusionDaysRemaining > 0 ? 0 :
            CombatMath.TroopDamage(garrison, army, fort, formation, false, 0, reply.UsesRockfallPower);
        int last = LastDay(unit.Soldiers, fieldLoss, fire, counter);
        long end = Math.Min(ReinforcementWindow, last + 1L);
        long damage = CombatMath.TroopDamage(army, garrison, formation, fort, true, target.Durability,
            increaseDurabilityDefense: forces.Companion.IncreaseDurabilityDefense) * Math.Max(0, end - fire);
        long walls = 0;
        if (attack.DamagesWalls)
        {
            bool close = new MapOccupancy(unit.Position, rules.UnitFootprint(unit))
                .IntersectsExpanded(rules.SettlementArea(target), MapCoordinates.UnitsPerCell);
            // Ranged siege alone cannot remove the final point of durability.
            if (close || !attack.RangedSiege)
                walls = CombatMath.DurabilityDamage(unit.Soldiers, army.Leadership, formation.AgainstWalls, target.Durability)
                    * Math.Max(0, end - (close ? fire : arrival));
        }
        return new(unit, fire, last, safe, counter > 0 && unit.Wounded > 0, damage, walls);
    }

    // Field losses start today. Counterfire begins when the column starts shooting.
    private static int LastDay(uint soldiers, long fieldLoss, int fire, uint counter)
    {
        if (fieldLoss + counter == 0) return int.MaxValue;
        long remaining = soldiers - 1L;
        if (fieldLoss > 0 && remaining / fieldLoss < fire) return (int)(remaining / fieldLoss);
        return (int)Math.Min(int.MaxValue, fire + (remaining - fieldLoss * fire) / (fieldLoss + counter));
    }

    private bool ShouldWithdraw(Column lead)
    {
        if (lead.Safe) return false;
        int start = lead.FireDay ?? 0;
        int deadline = (int)Math.Min(lead.LastDay, (long)start + ReinforcementWindow);
        bool Timely(Column c) => c.Unit.Id == lead.Unit.Id ||
            c.FireDay is int day && day <= deadline && c.LastDay >= Math.Max(start, day);

        long available = 0, damage = 0, walls = 0;
        bool exposed = false;
        foreach (var column in columns.Values)
        {
            if (!Timely(column)) continue;
            available += column.Unit.Soldiers;
            exposed |= column.Exposed;
            damage += column.Damage;
            walls += column.Walls;
        }
        HashSet<int>? field = null;
        foreach (var (enemy, victim, atSiege) in interceptors)
            if (atSiege || columns.TryGetValue(victim, out var column) && Timely(column)) (field ??= []).Add(enemy);
        long defense = battlefield.Defense(target, deadline, field);
        long minimum = policy.MinimumWave(defense);
        bool canFinish = target.Soldiers > 0 && damage >= target.Soldiers || walls >= target.Durability;
        if (!canFinish && (exposed || field is not null)) return available < minimum;
        long floor = minimum * 3 / 5 + defense * (Math.Max(0, 50 - lead.Unit.Morale) / 5) / 100;
        return available < floor;
    }
}
