using System.Collections.Immutable;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class SiegeAssessment(CorpsForces forces, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield)
{
    private Dictionary<int, SiegeForecast>? forecasts;
    private Dictionary<int, int>? garrisonLeaders;
    private HashSet<int>? evacuatingSites;

    internal void Invalidate(MilitaryChanges changes)
    {
        forecasts?.Clear();
        evacuatingSites = null;
        if (changes.Officers || changes.Owner || changes.Treasures || changes.Tasks) garrisonLeaders = null;
    }

    internal int GarrisonLeadership(int home)
    {
        if (garrisonLeaders is null)
        {
            // Officers who spent their action still defend, but officers on journeys do not.
            garrisonLeaders = [];
            var traveling = forces.World.Simulation.Tasks.Where(t => t.ForceId == forces.Owner && t.Journey is not null)
                .Select(t => t.OfficerId).ToHashSet();
            foreach (var person in forces.World.Officers)
            {
                if (person.SettlementId is not int place || person.OwnerId != forces.Owner || !person.IsServing ||
                    person.IsDormant || traveling.Contains(person.Id)) continue;
                garrisonLeaders[place] = Math.Max(garrisonLeaders.GetValueOrDefault(place), forces.Ability(person).Leadership);
            }
        }
        return garrisonLeaders.GetValueOrDefault(home);
    }

    internal CombatStrength FieldStrength(UnitState unit)
    {
        int leadership = 0;
        foreach (int id in unit.MemberPositions.Keys)
            if (forces.GetOfficer(id) is { } person) leadership = Math.Max(leadership, forces.Ability(person).Leadership);
        return new(unit.Soldiers, unit.Morale, leadership, 1, unit.Condition == UnitCondition.Confused ? 8 : 10);
    }

    internal SiegeForecast Forecast(SettlementState home)
    {
        forecasts ??= [];
        if (forecasts.TryGetValue(home.Id, out var existing)) return existing;
        Span<long> casualties = stackalloc long[ReinforcementWindow];
        Span<long> damage = stackalloc long[ReinforcementWindow];
        casualties.Clear();
        damage.Clear();
        int nearby = 0, firstContact = ReinforcementWindow;
        long incoming = 0, total = 0, exposure = 0, melee = 0, saved = 0;
        var profile = forces.Rules.Place(home).Combat;
        var garrison = new CombatStrength(home.Soldiers, home.Morale, GarrisonLeadership(home.Id), 1, 10);
        foreach (var enemy in battlefield.Pressure(home.Id, forces.Advanced))
        {
            if (navigation.ApproachDays(enemy, home.Id) is not int eta || eta >= ResponseDays) continue;
            total += enemy.Soldiers;
            if (enemy.HasEnteredDailyCycle && eta < 8) nearby++;
            int fire = FirstFireDays(home, enemy, eta);
            if (fire <= ReinforcementWindow) incoming += enemy.Soldiers;
            if (fire >= ReinforcementWindow || forces.Rules.CombatFormation(enemy) is not { } formation) continue;
            var strength = FieldStrength(enemy);
            var attack = forces.Rules.Formation(enemy).Attack;
            long ranged = GarrisonExposure(enemy, fire);
            exposure += ranged;

            long ordinary = profile is null || attack is null ? 0 : CombatMath.TroopDamage(strength, garrison, formation, profile,
                true, home.Durability, increaseDurabilityDefense: forces.Companion.IncreaseDurabilityDefense);
            // Compare the same force behind the wall and in a field formation.
            if (ranged == 0 && attack is not null && !forces.Breaching(enemy.FormationId) && profile is not null &&
                forces.Policy.Formations.TryGetValue(AiFormationRole.Defense, out int defense) &&
                forces.Rules.Formations.TryGetValue(defense, out var field) && field.Combat is { } fieldProfile)
            {
                melee += enemy.Soldiers;
                saved += (long)CombatMath.TroopDamage(strength, garrison, formation, fieldProfile, false, 0) - ordinary;
            }
            casualties[fire] += Math.Max(ordinary, ranged / (ReinforcementWindow - fire));

            if (attack?.DamagesWalls != true || enemy.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits)) continue;
            bool touching = new MapOccupancy(enemy.Position, forces.Rules.UnitFootprint(enemy))
                .IntersectsExpanded(forces.Rules.SettlementArea(home), MapCoordinates.UnitsPerCell);
            int contact = touching ? enemy.DepartureDaysRemaining : Math.Max(1, eta);
            int start = attack.RangedSiege ? fire : contact;
            if (start >= ReinforcementWindow) continue;
            if (!attack.RangedSiege || touching) firstContact = Math.Min(firstContact, contact);
            damage[start] += CombatMath.DurabilityDamage(enemy.Soldiers, strength.Leadership, formation.AgainstWalls, home.Durability);
        }
        long troops = home.Soldiers, walls = home.Durability, dailyTroops = 0, dailyWalls = 0;
        int troopDays = ReinforcementWindow + 1, wallDays = ReinforcementWindow + 1;
        for (int day = 0; day < ReinforcementWindow; day++)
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
        // Preserve the loss curve only for posts at risk. Compare different garrisons without
        // repeating the approach queries or the combat arithmetic.
        long[]? losses = Math.Min(troopDays, wallDays) <= ReinforcementWindow ? casualties.ToArray() : null;
        return forecasts[home.Id] = new(troopDays, wallDays, exposure, incoming, total, melee, nearby, strong, losses);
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
    private long GarrisonExposure(UnitState attacker, int eta, int horizon = ReinforcementWindow)
    {
        if (eta >= horizon) return 0;
        var formation = forces.Rules.Formation(attacker);
        int percent = formation.Attack?.RangedSiege == true || forces.HasRole(formation.Id, AiFormationRole.SiegeTower)
            ? 40 : 10;
        int shooters = 0;
        foreach (int id in attacker.MemberPositions.Keys)
        {
            if (forces.GetOfficer(id)?.EquippedTacticId is not int tacticId ||
                !forces.Rules.Tactics.TryGetValue(tacticId, out var tactic) ||
                tactic is not { Effect: TacticEffect.Martial, AffectsFacilities: true } ||
                !forces.Rules.SupportsTactic(tactic, formation, forces.Companion) ||
                forces.Rules.TacticContactRange(tactic, formation, forces.Companion) is not null) continue;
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
        int? leader = forces.Corps.IsRoot ? forces.Force.LeaderId : forces.Corps.LeaderId;
        return forces.Aggressive ? 10 : (leader is int id ? forces.GetOfficer(id)?.Personality : null) switch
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
        long losses = 0;
        foreach (var enemy in attackers)
        {
            const int horizon = ReinforcementWindow / 2;
            losses += GarrisonExposure(enemy, FirstFireDays(home, enemy, horizon), horizon);
        }
        long ready = home.Soldiers;
        if (ready >= losses) return null;
        const int deadline = 3;
        foreach (var unit in forces.World.Units)
        {
            if (unit.OwnerId != forces.Owner || !Active(unit) || !ReturningTo(unit, home.Id) ||
                !navigation.ArrivesWithin(unit, unit.EffectiveOrder!, deadline)) continue;
            ready += unit.Soldiers;
            if (ready >= losses) return null;
        }
        UnitState? best = null;
        int days = deadline + 1;
        foreach (var unit in available)
        {
            if (unit.ServicePlaceId != home.Id || unit.CommandedThisXun ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int target } ||
                !attackers.Any(a => a.Id == target && !forces.Breaching(a.FormationId)) ||
                navigation.OrderQuery.IsUnansweredSiege(target, home.Id) ||
                navigation.UnitTo(unit, home.Id) is not { } route || route.Days >= days) continue;
            best = unit;
            days = route.Days;
        }
        return best;
    }

    internal long SortieReserve(SettlementState home, bool unanswered)
    {
        var risk = Forecast(home);
        long normal = unanswered ? 8000 : 8000 + 4000 * Math.Min(5, risk.Nearby);
        if (risk.StrongDefense && !unanswered) normal = Math.Max(normal, risk.Melee);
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
                    forces.GetSettlement(from) is { } home && battlefield.Pressure(from, forces.Advanced).Length > 0 &&
                    (home.Soldiers == 0 || Forecast(home).FallDays <= ReinforcementWindow))
                    evacuatingSites.Add(from);
            return evacuatingSites;
        }
    }

    internal bool Withdrawing(SettlementState home) => EvacuatingSites.Contains(home.Id);
}
