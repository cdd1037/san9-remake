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

    // Forecast all partners once, but only issue orders to eligible columns of this corps.
    internal void Run(IEnumerable<int> candidates, MilitaryOrders orders, Func<UnitState, int, bool> withdraw)
    {
        ObserveInterceptors();
        foreach (var unit in forces.World.Units)
            if (CanSupport(unit)) columns.Add(unit.Id, Estimate(unit));

        var vanguard = RequestVanguard();
        var pending = candidates.Where(columns.ContainsKey).Select(id => columns[id])
            .Where(c => c != vanguard)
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

    private bool CanSupport(UnitState unit) => battlefield.AssaultOrder(unit, target) is not null;

    // Keep at most one independent chance to meet a promise. A column must
    // survive through the next order window after contact, not just reach it.
    private Column? RequestVanguard()
    {
        if (forces.AttackRequest is not { } request || request.TargetSettlementId != target.Id ||
            request.TargetForceId != target.OwnerId) return null;
        return columns.Values.Where(c => c.Unit.OwnerId == forces.Owner && c.FireDay is int fire &&
                fire < 10L * request.RemainingXun && c.LastDay >= (fire / 10 + 1L) * 10)
            .OrderBy(c => c.FireDay).ThenByDescending(c => c.LastDay).ThenBy(c => c.Unit.Id)
            .FirstOrDefault(c => navigation.DirectAssaultDays(c.Unit, c.Unit.EffectiveOrder!) is not null);
    }

    private void ObserveInterceptors()
    {
        foreach (var enemy in forces.World.Units)
        {
            if (enemy.OwnerId != target.OwnerId || !CanContribute(enemy) ||
                enemy.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int id } order ||
                forces.GetUnit(id) is not { } victim || forces.Rules.CombatFormation(enemy) is null) continue;
            // A sortie at the walls still defends the site if its opponent loses formation or withdraws.
            bool atSiege = victim.ContactTarget is { IsSettlement: true } site && site.Id == target.Id &&
                battlefield.PartnersAgainst(target, victim.OwnerId);
            bool supporting = CanSupport(victim);
            if (!atSiege && !supporting) continue;
            bool engaged = enemy.ContactTarget is { IsSettlement: false } hit && hit.Id == id;
            if (!engaged && !navigation.ArrivesWithin(enemy, order, ReinforcementWindow)) continue;
            interceptors.Add((enemy.Id, id, atSiege));
        }
    }

    private Column Estimate(UnitState unit)
    {
        int? eta = navigation.ApproachDays(unit, target.Id);
        var exchange = sieges.Assault(target, unit, eta);
        bool safe = exchange.Unanswered && !interceptors.Any(i => i.Victim == unit.Id);
        int last = exchange.LastDay;
        var rules = forces.Rules;
        var position = navigation.AssaultPosition(unit, target.Id);
        var deployed = rules.Formation(unit, position);
        if (eta is not int arrival || exchange.Fire is not int fire || fire >= ReinforcementWindow ||
            rules.EffectiveFormation(unit, position).Combat is not { } formation || rules.Place(target).Combat is not { } fort ||
            deployed.Attack is not { } attack)
            return new(unit, exchange.Fire, last, safe, false, 0, 0);

        var army = exchange.Army;
        long end = Math.Min(ReinforcementWindow, last + 1L);
        long damage = CombatMath.TroopDamage(army, garrison, formation, fort, true, target.Durability,
            increaseDurabilityDefense: forces.Companion.IncreaseDurabilityDefense) * Math.Max(0, end - fire);
        long walls = 0;
        if (attack.DamagesWalls)
        {
            bool close = new MapOccupancy(unit.Position, rules.UnitFootprint(unit))
                .IntersectsExpanded(rules.SettlementArea(target), MapCoordinates.UnitsPerCell);
            // Ranged siege alone cannot remove the final point of durability.
            if (close || !CombatMath.StopsAtRange(deployed, target))
                walls = CombatMath.DurabilityDamage(unit.Soldiers, army.Leadership, formation.AgainstWalls, target.Durability)
                    * Math.Max(0, end - (close ? fire : arrival));
        }
        return new(unit, fire, last, safe, exchange.Counter > 0 && unit.Wounded > 0, damage, walls);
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
