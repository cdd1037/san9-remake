using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // A single pass over the attackers, then prefix sums over the ten possible starting days.
    // No movement simulation, random draws or knowledge of future tactic activations.
    private readonly record struct SiegeForecast(int TroopDays, int WallDays, long Exposure,
        long Incoming, long Total, long Melee, int Nearby, bool StrongDefense, long[]? Losses)
    {
        public int FallDays => Math.Min(TroopDays, WallDays);
        // Deployment and daily battle order do not guarantee entry on the day the post falls.
        public int ReliefDeadline => Math.Max(1, FallDays - 1);

        public int DaysHolding(long soldiers)
        {
            if (soldiers <= 0) return 0;
            if (Losses is null) return FallDays;
            for (int i = 0; i < Losses.Length; i++)
                if (Losses[i] >= soldiers) return Math.Min(i + 1, WallDays);
            return WallDays;
        }
        public bool Breach => WallDays <= ReinforcementWindow && WallDays <= TroopDays;
    }

    private Dictionary<int, SiegeForecast>? forecasts;

    private Dictionary<int, int>? garrisonLeaders;

    private int GarrisonLeadership(int home)
    {
        if (garrisonLeaders is null)
        {
            // Officers who spent their action still defend, but officers on journeys do not.
            garrisonLeaders = [];
            var traveling = World.Simulation.Tasks.Where(t => t.ForceId == Owner && t.Journey is not null)
                .Select(t => t.OfficerId).ToHashSet();
            foreach (var person in World.Officers)
            {
                if (person.SettlementId is not int place || person.OwnerId != Owner || !person.IsServing ||
                    person.IsDormant || traveling.Contains(person.Id)) continue;
                garrisonLeaders[place] = Math.Max(garrisonLeaders.GetValueOrDefault(place), Ability(person).Leadership);
            }
        }
        return garrisonLeaders.GetValueOrDefault(home);
    }

    private CombatStrength FieldStrength(UnitState unit)
    {
        int leadership = 0;
        foreach (int id in unit.MemberPositions.Keys)
            if (engine.GetOfficer(id) is { } person) leadership = Math.Max(leadership, Ability(person).Leadership);
        return new(unit.Soldiers, unit.Morale, leadership, 1, unit.Condition == UnitCondition.Confused ? 8 : 10);
    }

    private SiegeForecast Forecast(SettlementState home)
    {
        Refresh();
        forecasts ??= [];
        if (forecasts.TryGetValue(home.Id, out var existing)) return existing;
        Span<long> casualties = stackalloc long[ReinforcementWindow];
        Span<long> damage = stackalloc long[ReinforcementWindow];
        casualties.Clear();
        damage.Clear();
        int nearby = 0, firstContact = ReinforcementWindow;
        long incoming = 0, total = 0, exposure = 0, melee = 0, saved = 0;
        var profile = rules.Place(home).Combat;
        var garrison = new CombatStrength(home.Soldiers, home.Morale, GarrisonLeadership(home.Id), 1, 10);
        foreach (var enemy in Pressure(home.Id, Advanced))
        {
            if (ApproachDays(enemy, home.Id) is not int eta || eta >= ResponseDays) continue;
            total += enemy.Soldiers;
            if (enemy.HasEnteredDailyCycle && eta < 8) nearby++;
            int fire = FirstFireDays(home, enemy, eta);
            if (fire <= ReinforcementWindow) incoming += enemy.Soldiers;
            if (fire >= ReinforcementWindow || rules.CombatFormation(enemy) is not { } formation) continue;
            var strength = FieldStrength(enemy);
            var attack = rules.Formation(enemy).Attack;
            long ranged = GarrisonExposure(enemy, fire);
            exposure += ranged;

            long ordinary = profile is null || attack is null ? 0 : CombatMath.TroopDamage(strength, garrison, formation, profile,
                true, home.Durability, increaseDurabilityDefense: engine.Companion.IncreaseDurabilityDefense);
            // Compare the same force behind the wall and in a field formation.
            if (ranged == 0 && attack is not null && !Breaching(enemy.FormationId) && profile is not null &&
                Policy.Formations.TryGetValue(OriginalAiFormationRole.Defense, out int defense) &&
                rules.Formations.TryGetValue(defense, out var field) && field.Combat is { } fieldProfile)
            {
                melee += enemy.Soldiers;
                saved += (long)CombatMath.TroopDamage(strength, garrison, formation, fieldProfile, false, 0) - ordinary;
            }
            casualties[fire] += Math.Max(ordinary, ranged / (ReinforcementWindow - fire));

            if (attack?.DamagesWalls != true || enemy.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits)) continue;
            bool touching = new MapOccupancy(enemy.Position, rules.UnitFootprint(enemy))
                .IntersectsExpanded(rules.SettlementArea(home), MapCoordinates.UnitsPerCell);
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
            rules.FacilityAttack(home).Attack is not null;
        // Preserve the loss curve only for posts at risk. Compare different garrisons without
        // repeating the approach queries or the combat arithmetic.
        long[]? losses = Math.Min(troopDays, wallDays) <= ReinforcementWindow ? casualties.ToArray() : null;
        return forecasts[home.Id] = new(troopDays, wallDays, exposure, incoming, total, melee, nearby, strong, losses);
    }
}
