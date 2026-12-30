using System.Collections.Immutable;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class SiegeAssessment(CorpsForces forces, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, GarrisonIntel garrisons)
{
    private Dictionary<int, SiegeForecast>? forecasts;
    private HashSet<int>? evacuatingSites;
    private Dictionary<int, Exchange>? exchanges;
    private Dictionary<int, Firepower>? incomingFire;

    internal void Invalidate()
    {
        forecasts?.Clear();
        exchanges?.Clear();
        incomingFire?.Clear();
        evacuatingSites = null;
    }

    internal CombatStrength GarrisonStrength(SettlementState home) => garrisons.Strength(home);

    // At a foreign post, Pressure excludes our own formations and recognized partners.
    // An opponent may wear down the walls or take the city before we can get there.
    internal SiegeForecast Contest(SettlementState target) =>
        battlefield.Pressure(target.Id).Length == 0 ? default : Forecast(target);

    internal CombatStrength FieldStrength(UnitState unit)
    {
        int leadership = 0;
        foreach (int id in unit.MemberPositions.Keys)
            if (forces.GetOfficer(id) is { } person) leadership = Math.Max(leadership, forces.Ability(person).Leadership);
        return new(unit.Soldiers, unit.Morale, leadership, 1, unit.Condition == UnitCondition.Confused ? 8 : 10);
    }

    // Field losses start today. Counterfire begins when the column starts shooting.
    private static int LastDay(uint soldiers, long fieldLoss, int fire, uint counter)
    {
        if (fieldLoss + counter == 0) return int.MaxValue;
        long remaining = soldiers - 1L;
        if (fieldLoss > 0 && remaining / fieldLoss < fire) return (int)(remaining / fieldLoss);
        return (int)Math.Min(int.MaxValue, fire + (remaining - fieldLoss * fire) / (fieldLoss + counter));
    }

    internal uint Counterfire(SettlementState target, CombatStrength army, CombatProfile formation)
    {
        var reply = forces.Rules.FacilityAttack(target);
        return reply.Attack is null || target.ConfusionDaysRemaining > 0 || forces.Rules.Place(target).Combat is not { } fort
            ? 0 : CombatMath.TroopDamage(garrisons.Strength(target), army, fort, formation, false, 0, reply.UsesRockfallPower);
    }

    internal readonly record struct Exchange(CombatStrength Army, int? Fire, int LastDay, uint Counter, bool Unanswered);

    // Withdrawal and reinforcement use the same survival window. Only the unit's
    // effective assault target can be queried within one snapshot.
    internal Exchange Assault(SettlementState target, UnitState unit, int? arrival)
    {
        exchanges ??= [];
        if (exchanges.TryGetValue(unit.Id, out var known)) return known;
        var army = FieldStrength(unit);
        int? fire = arrival is int day ? FirstFireDays(target, unit, day) : null;
        var contact = navigation.AssaultPosition(unit, target.Id);
        if (forces.Rules.EffectiveFormation(unit, contact).Combat is not { } formation)
            return new(army, fire, arrival ?? 0, 0, false);
        var current = forces.Rules.CombatFormation(unit);
        long fieldLoss = 0;
        foreach (var enemy in forces.World.Units)
            if (current is not null && enemy.OwnerId == target.OwnerId && CanContribute(enemy) &&
                enemy.ContactTarget is { IsSettlement: false } hit && hit.Id == unit.Id &&
                forces.Rules.CombatFormation(enemy) is { } offense)
                fieldLoss += CombatMath.TroopDamage(FieldStrength(enemy), army, offense, current, false, 0);
        bool unanswered = fire == 0 && navigation.OrderQuery.IsUnansweredSiege(unit.Id, target.Id);
        uint counter = unanswered || fire is null ? 0 : Counterfire(target, army, formation);
        int last = LastDay(unit.Soldiers, fieldLoss, fire ?? 0, counter);
        return exchanges[unit.Id] = new(army, fire, last, counter, unanswered);
    }

    // Each attacker contributes to one projected siege. Rank interceptions by the
    // losses it can cause before the same deadline used for relief and evacuation.
    internal readonly record struct Firepower(int Fire, long Troops, int Contact = 0, int Walls = 0)
    {
        internal long Loss(SiegeForecast forecast) =>
            Troops * Math.Max(0, Math.Min(forecast.FallDays, ReinforcementWindow) - Fire);

        internal long Breach(SiegeForecast forecast) =>
            forecast.Breach ? (long)Walls * Math.Max(0, forecast.WallDays - Contact) : 0;
    }

    internal Firepower Threat(SettlementState home, UnitState enemy, int arrival)
    {
        _ = Forecast(home);
        if (incomingFire?.TryGetValue(enemy.Id, out var damage) == true) return damage;
        return new(FirstFireDays(home, enemy, arrival), 0);
    }

    internal SiegeForecast Forecast(SettlementState home)
    {
        forecasts ??= [];
        if (forecasts.TryGetValue(home.Id, out var existing)) return existing;
        // A relief decision is revisited next turn. A race can occupy an army for
        // several turns. Project the known arrivals further, without inventing new ones.
        return forecasts[home.Id] = ProjectSiege(home, home.OwnerId == forces.Owner ? ReinforcementWindow : 2 * ResponseDays);
    }

    // Surviving this turn does not imply a loss on day eleven. Check the next turn
    // before ruling out a returning army, without changing this turn's fire estimates.
    internal int ExtendedReliefDeadline(SettlementState home) => ProjectSiege(home, ResponseDays).ReliefDeadline;

    private SiegeForecast ProjectSiege(SettlementState home, int horizon)
    {
        bool immediate = horizon == ReinforcementWindow;
        Span<long> casualties = stackalloc long[horizon];
        Span<long> damage = stackalloc long[horizon];
        casualties.Clear();
        damage.Clear();
        int nearby = 0, firstContact = horizon, firstArrival = ResponseDays;
        long incoming = 0, total = 0, exposure = 0, melee = 0, saved = 0;
        var garrison = garrisons.Strength(home);
        foreach (var enemy in battlefield.Pressure(home.Id))
        {
            if (navigation.ApproachDays(enemy, home.Id) is not int eta || eta >= ResponseDays) continue;
            firstArrival = Math.Min(firstArrival, eta);
            total += enemy.Soldiers;
            if (enemy.HasEnteredDailyCycle && eta < 8) nearby++;
            int fire = FirstFireDays(home, enemy, eta);
            if (fire <= ReinforcementWindow) incoming += enemy.Soldiers;
            if (fire >= horizon) continue;
            var hit = ProjectFire(home, enemy, garrison, eta, fire, horizon, immediate);
            if (hit is null) continue;
            var (power, contact, ranged, advantage) = hit.Value;
            exposure += ranged;
            if (advantage.HasValue)
            {
                melee += enemy.Soldiers;
                saved += advantage.Value;
            }
            casualties[fire] += power.Troops;
            damage[power.Contact] += power.Walls;
            firstContact = Math.Min(firstContact, contact);
            if (immediate) (incomingFire ??= [])[enemy.Id] = power;
        }
        long troops = home.Soldiers, walls = home.Durability, dailyTroops = 0, dailyWalls = 0;
        int troopDays = horizon + 1, wallDays = horizon + 1;
        for (int day = 0; day < horizon; day++)
        {
            dailyTroops += casualties[day];
            dailyWalls += damage[day];
            troops -= dailyTroops;
            casualties[day] = home.Soldiers - troops;
            walls -= dailyWalls;
            if (troops <= 0) troopDays = Math.Min(troopDays, day + 1);
            // Ranged wall attacks alone cannot destroy the final point of durability.
            if (walls <= 0 && day >= firstContact) wallDays = Math.Min(wallDays, day + 1);
        }
        bool strong = saved > 0 && melee > 0 && melee * 2 >= incoming && home.Morale >= 50 &&
            home.Durability > home.MaxDurability / 2 && wallDays > ReinforcementWindow &&
            forces.Rules.FacilityAttack(home).Attack is not null;
        // Reuse the same daily curve for a relief deadline or a race to a foreign post.
        long[]? losses = Math.Min(troopDays, wallDays) <= ReinforcementWindow ||
            home.OwnerId != forces.Owner && total > 0 ? casualties.ToArray() : null;
        return new(troopDays, wallDays, exposure, incoming, total, melee, nearby, strong, losses, firstArrival);
    }

    private (Firepower Power, int FirstContact, long Exposure, long? Advantage)? ProjectFire(
        SettlementState home, UnitState enemy, CombatStrength garrison, int eta, int fire, int horizon, bool compareField)
    {
        var position = navigation.AssaultPosition(enemy, home.Id);
        if (forces.Rules.EffectiveFormation(enemy, position).Combat is not { } formation) return null;
        var strength = FieldStrength(enemy);
        var deployed = forces.Rules.Formation(enemy, position);
        var attack = deployed.Attack;
        var profile = forces.Rules.Place(home).Combat;
        long ranged = GarrisonExposure(enemy, deployed, home, fire, horizon);
        long ordinary = profile is null || attack is null ? 0 : CombatMath.TroopDamage(strength, garrison, formation, profile,
            true, home.Durability, increaseDurabilityDefense: forces.Companion.IncreaseDurabilityDefense);
        // Compare the same force behind the wall and in a field formation.
        long? advantage = null;
        if (compareField && ranged == 0 && attack is not null && !forces.Breaching(deployed.Id) && profile is not null &&
            forces.Policy.Formations.TryGetValue(AiFormationRole.Defense, out int defense) &&
            forces.Rules.Formations.TryGetValue(defense, out var field) && field.Combat is { } fieldProfile)
            advantage = (long)CombatMath.TroopDamage(strength, garrison, formation, fieldProfile, false, 0) - ordinary;

        var power = new Firepower(fire, Math.Max(ordinary, ranged / (horizon - fire)));
        if (attack?.DamagesWalls != true || enemy.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits))
            return (power, horizon, ranged, advantage);
        bool touching = new MapOccupancy(enemy.Position, forces.Rules.UnitFootprint(enemy))
            .IntersectsExpanded(forces.Rules.SettlementArea(home), MapCoordinates.UnitsPerCell);
        int contact = touching ? enemy.DepartureDaysRemaining : Math.Max(1, eta);
        int start = attack.RangedSiege ? fire : contact;
        if (start >= horizon) return (power, horizon, ranged, advantage);
        int walls = CombatMath.DurabilityDamage(enemy.Soldiers, strength.Leadership, formation.AgainstWalls, home.Durability);
        int first = touching || !CombatMath.StopsAtRange(deployed, home) ? contact : horizon;
        return (power with { Contact = start, Walls = walls }, first, ranged, advantage);
    }

    // Inbound troops already reduce stock demand. Do not rely on them to keep the
    // destination open for another distant convoy. Losses only increase up to entry.
    internal bool CanHoldUntil(SettlementState home, int days)
    {
        var garrison = garrisons.Strength(home);
        long troops = home.Soldiers, walls = home.Durability;
        bool contact = false;
        foreach (var enemy in battlefield.Pressure(home.Id))
        {
            if (navigation.ApproachDays(enemy, home.Id) is not int eta) continue;
            int fire = FirstFireDays(home, enemy, eta);
            if (fire >= days || ProjectFire(home, enemy, garrison, eta, fire, days, false) is not { } hit) continue;
            var power = hit.Power;
            troops -= power.Troops * (days - fire);
            walls -= (long)power.Walls * (days - power.Contact);
            contact |= hit.FirstContact < days;
        }
        return troops > 0 && (!contact || walls > 0);
    }

    internal bool WorthRelief(SettlementState home, long delivered, int days)
    {
        if (delivered >= MinimumRoutineLoad) return true;
        if (delivered <= 0) return false;
        // A small column must change the outcome after counting troops already on the way.
        var risk = WithReturns(home, Forecast(home));
        return risk.FallDays <= ReinforcementWindow && days <= risk.ReliefDeadline &&
            risk.DaysHolding(home.Soldiers + delivered) > ReinforcementWindow;
    }

    // Returning troops change the time available both for evacuation and for an
    // interception from another post. A later convoy cannot rescue an earlier loss.
    internal SiegeForecast WithReturns(SettlementState home, SiegeForecast risk)
    {
        if (risk.FallDays > ReinforcementWindow) return risk;
        Span<long> arrivals = stackalloc long[ReinforcementWindow];
        arrivals.Clear();
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !CanContribute(unit) || !ReturningTo(unit, home.Id) ||
                navigation.OrderDays(unit, unit.EffectiveOrder!, ReinforcementWindow) is not int days ||
                days > ReinforcementWindow) continue;
            arrivals[Math.Max(1, days) - 1] += unit.Soldiers;
        }
        // Keep the cached forecast untouched. Only count relief if the post still stands on arrival.
        long[]? adjusted = null;
        for (int day = 0; day < risk.ReliefDeadline; day++)
        {
            if (arrivals[day] == 0) continue;
            adjusted ??= (long[])risk.Losses!.Clone();
            for (int i = day; i < adjusted.Length; i++) adjusted[i] -= arrivals[day];
            var supported = risk with { Losses = adjusted };
            int fall = supported.DaysHolding(home.Soldiers);
            risk = supported with { TroopDays = fall };
            if (fall > ReinforcementWindow) break;
        }
        return risk;
    }

    internal int SiegeApproachDays(SettlementState home, UnitState attacker)
    {
        if (attacker.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
            order.SettlementId != home.Id || !forces.IsSiege(navigation.AssaultFormation(attacker, home.Id).Id) ||
            navigation.ApproachDays(attacker, home.Id) is not int eta) return 0;
        return Math.Clamp(FirstFireDays(home, attacker, eta) - attacker.DepartureDaysRemaining, 0, ReinforcementWindow);
    }

    // Some formations keep advancing while already shooting. The route ends at their stopping
    // point, so use actual reach for fire already possible or within one more map cell.
    internal int FirstFireDays(SettlementState home, UnitState attacker, int eta)
    {
        if (eta <= attacker.DepartureDaysRemaining || attacker.ActiveWaypoint is not null) return eta;
        var formation = forces.Rules.Formation(attacker);
        if (formation.Attack is not { Range: > 1, RequiresWaterContact: false } attack) return eta;
        var area = new MapOccupancy(attacker.Position, forces.Rules.UnitFootprint(attacker));
        var target = forces.Rules.SettlementArea(home);
        int range = forces.Rules.AttackRange(attack, area, target, true);
        if (range <= 0) return eta;
        if (area.IntersectsExpanded(target, range)) return attacker.DepartureDaysRemaining;
        int next = (int)Math.Min(int.MaxValue, (long)range + MapCoordinates.UnitsPerCell);
        return area.IntersectsExpanded(target, next)
            ? Math.Min(eta, attacker.DepartureDaysRemaining + 1) : eta;
    }

    // A field order can reduce enemy strength, but does not stop an attacker firing at the garrison.
    // Estimate one order interval of exposure, including troops already assigned an interceptor.
    private long GarrisonExposure(UnitState attacker, FormationRule formation, SettlementState home, int eta, int horizon)
    {
        if (eta >= horizon) return 0;
        int percent = formation.Attack?.RangedSiege == true || forces.HasRole(formation.Id, AiFormationRole.SiegeTower)
            ? 40 : 10;
        int shooters = 0;
        foreach (int id in attacker.MemberPositions.Keys)
        {
            if (forces.GetOfficer(id)?.EquippedTacticId is not int tacticId ||
                !forces.Rules.Tactics.TryGetValue(tacticId, out var tactic) ||
                tactic.Effect != TacticEffect.Martial ||
                forces.Rules.ResolveAttackTactic(tactic, formation, forces.Companion, forces.Rules.Place(home).Position,
                    facility: true) is null) continue;
            if (++shooters == 4) break;
        }
        // Short-range opponents without ranged tactics are handled by the normal field balance.
        if (shooters == 0 && formation.Attack is not { Range: > 1 }) return 0;
        percent += 5 * shooters;
        int days = horizon - Math.Max(0, eta);
        return (long)attacker.Soldiers * percent * days / (100 * ReinforcementWindow);
    }

    private int GarrisonCaution()
    {
        return forces.Aggressive ? 10 : forces.Caution switch
        {
            0 => 15,
            2 => 30,
            3 => 35,
            _ => 25
        };
    }

    internal long GarrisonFloor(SettlementState home, long exposure)
    {
        if (exposure == 0) return 0;
        int buffer = GarrisonCaution();
        if (home.Morale < 50) buffer += 10;
        return exposure + exposure * buffer / 100;
    }

    // Only divert an existing local interception when the garrison itself is unlikely to last
    // half a turn. Keep pressure on breachers and on siege units the building cannot answer.
    internal UnitState? EmergencyReturn(SettlementState home, UnitState[] attackers, UnitState[] available)
    {
        if (attackers.Length == 0 || !available.Any(u => u.ServicePlaceId == home.Id &&
            u.EffectiveOrder?.Kind == MilitaryOrderKind.AttackUnit)) return null;
        const int horizon = ReinforcementWindow / 2;
        long losses = 0;
        foreach (var enemy in attackers)
            if (navigation.ApproachDays(enemy, home.Id) is int arrival)
                losses += GarrisonExposure(enemy, navigation.AssaultFormation(enemy, home.Id), home,
                    FirstFireDays(home, enemy, arrival), horizon);
        const int deadline = 3;
        if (home.Soldiers >= losses || home.Soldiers + battlefield.TimelyIncoming(home.Id, deadline) >= losses)
            return null;
        UnitState? best = null;
        int days = deadline + 1;
        foreach (var unit in available)
        {
            if (unit.ServicePlaceId != home.Id || unit.CommandedThisXun ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int target } ||
                !attackers.Any(a => a.Id == target && !forces.Breaching(navigation.AssaultFormation(a, home.Id).Id)) ||
                navigation.OrderQuery.IsUnansweredSiege(target, home.Id) ||
                navigation.UnitTo(unit, home.Id) is not { } route || route.Days >= days) continue;
            best = unit;
            days = route.Days;
        }
        return best;
    }

    internal long SortieReserve(SettlementState home, bool urgent)
    {
        var risk = Forecast(home);
        long normal = urgent ? 8000 : 8000 + 4000 * Math.Min(5, risk.Nearby);
        if (risk.StrongDefense && !urgent) normal = Math.Max(normal, risk.Melee);
        return Math.Max(normal, GarrisonFloor(home, risk.Exposure));
    }

    // A successful evacuation is an ordinary return order. Other corps must not refill the
    // abandoned post in the same planning phase, including after a continuation.
    internal IReadOnlySet<int> EvacuatingSites
    {
        get
        {
            if (evacuatingSites is not null) return evacuatingSites;
            evacuatingSites = [];
            foreach (var unit in forces.World.Units)
                if (unit.OwnerId == forces.Owner && !unit.HasEnteredDailyCycle && unit.ServicePlaceId is int from &&
                    unit.Order is { Kind: MilitaryOrderKind.Return, SettlementId: int to } && to != from &&
                    forces.GetSettlement(from) is { } home && battlefield.Pressure(from).Length > 0 &&
                    (home.Soldiers == 0 || Forecast(home).FallDays <= ReinforcementWindow))
                    evacuatingSites.Add(from);
            return evacuatingSites;
        }
    }

    internal bool Withdrawing(SettlementState home) => EvacuatingSites.Contains(home.Id);
}
