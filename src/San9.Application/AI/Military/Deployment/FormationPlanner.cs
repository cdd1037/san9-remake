using System.Collections.Immutable;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Deployment;

internal sealed class FormationPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, TacticSelection selection, AiRandom random)
{
    private readonly Dictionary<int, (int Land, int? Naval)?> attackFormations = [];

    internal void Invalidate() => attackFormations.Clear();

    internal (int Land, int? Naval)? AttackFormation(int home)
    {
        if (!attackFormations.TryGetValue(home, out var pair))
            attackFormations[home] = pair = forces.CommandersAt(home).FirstOrDefault() is { } commander ? Basic([commander]) : null;
        return pair;
    }

    internal (int Land, int? Naval)? Basic(OfficerState[] people, bool march = false, long? money = null)
    {
        long budget = money ?? forces.Corps.Treasury.Money;
        var land = AvailableFormations(people, false, budget);
        var choice = march && forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int preferred)
            ? land.FirstOrDefault(f => f.Id == preferred) : null;
        choice ??= land.FirstOrDefault();
        if (choice is null) return null;
        var naval = AvailableFormations(people, true, budget - choice.DeploymentCost)
            .FirstOrDefault(f => f.Id == forces.Rules.BasicNavalFormationId && forces.Rules.ValidFormationPair(choice.Id, f.Id));
        return (choice.Id, naval?.Id);
    }

    private FormationRule[] AvailableFormations(OfficerState[] people, bool naval, long money) => forces.Rules.Formations.Values
        .Where(f => f.TravelMode == (naval ? TravelMode.Water : TravelMode.Land) && f.Id != forces.Rules.UnformedFormationId &&
            forces.Rules.CanSelectFormation(forces.Force, f.Id) && f.DeploymentCost <= money && f.OfficerCapacity >= people.Length &&
            (f.RequiredTacticId is not int required || selection.HasTactic(people, required)))
        .OrderBy(f => f.Id).ToArray();

    private bool CanVacate(SettlementState home, uint soldiers) =>
        home.Soldiers == soldiers && !battlefield.ExpectsGarrison(home) &&
        !orders.Campaigns.Any(c => c.BaseId == home.Id && c.Preparing);

    internal OfficerState[] AssaultTeam(SettlementState home, OfficerState[] officers, uint soldiers, long money, bool detachment,
        bool request, int remaining = 0)
    {
        // This changes only the deputy seat, never the number of available commanders.
        if (home.Kind == SettlementKind.Facility && remaining == 0 && officers.Length == 2 &&
            !forces.Force.IsBarbarian && !officers.Any(p => orders.ReservedOfficers?.Contains(p.Id) == true) &&
            CanVacate(home, soldiers) &&
            Basic(officers, money: money) is { } both && forces.FormationCapacity(both) >= soldiers &&
            (forces.Rules.BasicNavalFormationId is null || both.Naval is not null))
            return officers;
        if (!detachment) return selection.AttackPeople(officers, request, remaining, coordinated: !request);
        // Keep the primary commander available when another officer can take the post alone.
        var leader = officers.Skip(1).Where(p => forces.Capacity(p) >= soldiers)
            .OrderBy(forces.Capacity).ThenByDescending(p => forces.Ability(p).Leadership)
            .FirstOrDefault(p => Basic([p], money: money) is { } pair && forces.FormationCapacity(pair) >= soldiers);
        return [leader ?? officers[0]];
    }

    private FormationRule? DeploymentFormation(FormationRule[] land, OfficerState[] people,
        List<int> assigned, UnitState? target, bool fallback)
    {
        FormationRule? Role(AiFormationRole role) => forces.Policy.Formations.TryGetValue(role, out int id) ? land.FirstOrDefault(f => f.Id == id) : null;
        if (fallback) return Role(AiFormationRole.March);
        if (forces.Force.IsBarbarian) return land.FirstOrDefault(f => !f.IsCommon);
        FormationRule? selected = null;
        var categories = assigned.Select(id => forces.Rules.Tactics[id].Category).ToArray();
        int f = categories.Count(c => c == 0), h = categories.Count(c => c == 1), b = categories.Count(c => c == 2), c = categories.Count(c => c == 3);
        if (f + h + b + c == 0) selected = Role(AiFormationRole.Defense);
        else if (h >= f && h >= h + b && h >= b + c && (target is null ||
            !forces.World.Officers.Any(p => p.UnitId == target.Id &&
                target.MemberPositions.TryGetValue(p.Id, out var position) && position.Rank == BattleRank.Front) ||
            forces.World.Officers.Where(p => p.UnitId == target.Id).Max(p => forces.Ability(p).War) < people.Max(p => forces.Ability(p).War)))
            selected = Role(AiFormationRole.Cavalry);
        if (selected is null && b + c >= f && b + c >= h && b + c >= h + b) selected = Role(AiFormationRole.MixedRanged);
        if (selected is null && h + b >= f && h + b >= h && h + b >= b + c) selected = Role(AiFormationRole.Mobile);
        if (selected is null && f >= h && f >= h + b && f >= b + c)
            selected = Role(random.Next(2) == 0 ? AiFormationRole.Infantry : AiFormationRole.Envelopment);
        return selected ?? land.MaxBy(f => f.Combat is { } profile ? (long)profile.AgainstUnits + profile.Defense : 0);
    }

    private (int Land, int? Naval)? Pair(OfficerState[] people, FormationRule selected, long budget,
        bool preferNaval, bool fallback)
    {
        var water = AvailableFormations(people, true, budget - selected.DeploymentCost)
            .Where(f => forces.Rules.ValidFormationPair(selected.Id, f.Id)).ToArray();
        int? naval = preferNaval
            ? forces.Policy.NavalPriority.Select(id => water.FirstOrDefault(f => f.Id == id)).OfType<FormationRule>().FirstOrDefault()?.Id : null;
        naval ??= water.FirstOrDefault(f => f.Id == forces.Rules.BasicNavalFormationId)?.Id;
        if (forces.Force.IsBarbarian && !fallback)
        {
            naval = water.FirstOrDefault(f => !f.IsCommon)?.Id;
            if (naval is null && forces.Rules.BasicNavalFormationId is not null) return null;
        }
        return naval is null && forces.Rules.BasicNavalFormationId is not null ? null : (selected.Id, naval);
    }

    internal Sortie? PlanSortie(SettlementState source, OfficerState[] people, uint soldiers, MilitaryOrder order,
        SettlementState? building, UnitState? target, bool deployment, bool fallback, int delay, long money,
        AssaultWave wave = default, WorldPosition? waypoint = null)
    {
        var basic = Basic(people, fallback, money);
        if (basic is null) return null;
        var policies = forces.Policies(fallback);
        bool escort = false;
        // Enemy occupancy depends on the policy, including when checking a faster alternative.
        UnitPolicies PoliciesFor(int landId) => escort && Field(forces.Rules.Formations[landId])
            ? policies with { AttackApproachingEnemies = true } : policies;
        Route? Approach(int landId, int? ship, uint troops) => waypoint is { } via
            ? navigation.Via(source, landId, ship, order, troops, via, PoliciesFor(landId))
            : navigation.RouteFrom(source, landId, ship, order, PoliciesFor(landId), troops);
        var initial = Approach(basic.Value.Land, basic.Value.Naval, waypoint is null ? 1 : soldiers);
        if (initial is null) return null;
        bool harbor = building is not null && forces.Rules.TryPlace(building, out var place) &&
            place.FacilityTypeId is int type && forces.Rules.Facilities[type].IsHarbor;
        var tactics = new Dictionary<int, int?>();
        var assigned = new List<int>();
        foreach (var p in people)
        {
            int? tactic = selection.Tactic(p, assigned, target, initial.Slow, deployment, fallback, harbor || initial.EndsOnWater);
            tactics.Add(p.Id, tactic); if (tactic is int id) assigned.Add(id);
        }
        var land = AvailableFormations(people, false, money);
        var commander = forces.Governance.SelectCommander(people, forces.Abilities)!;
        uint available = Math.Min(soldiers, forces.Capacity(commander));
        uint minimum = fallback ? 1u : deployment ? 8000u : MinimumAttack(source);
        Route? Check((int Land, int? Naval) formations, out uint amount)
        {
            amount = Math.Min(available, forces.Rules.Formations[formations.Land].SoldierCapacity);
            if (formations.Naval is int naval) amount = Math.Min(amount, forces.Rules.Formations[naval].SoldierCapacity);
            if (amount < minimum) return null;
            var path = Approach(formations.Land, formations.Naval, amount);
            return order.Kind == MilitaryOrderKind.AttackSettlement && path is { HostileBuilding: true } ? null : path;
        }
        var equipment = order.Kind == MilitaryOrderKind.AttackSettlement && !forces.Force.IsBarbarian && !initial.Obstacle &&
            building is { CanHostPersons: true } && (building.Soldiers == 0 || wave.Detachment) && building.Facility?.BuilderUnitId is null
            ? OccupationPair(people, land, building, initial, available, money) : null;
        bool triedOccupation = equipment.HasValue;
        var route = equipment is { } fast ? Check(fast, out soldiers) : null;
        bool occupation = route is { Obstacle: false } && building is not null &&
            (building.OwnerId is null || battlefield.Defense(building, route.Days) == 0);
        bool lightAttack = wave.Detachment && route is { Obstacle: false };
        if (!occupation && !lightAttack)
        {
            (var primary, var alternate, var fastest, escort) = !fallback && !deployment && !forces.Force.IsBarbarian && building is not null
                ? AttackFormations(land, assigned, building, initial, harbor, wave, available)
                : (DeploymentFormation(land, people, assigned, target, fallback), null, null, false);
            if (primary is null) return null;
            bool preferNaval = !fallback && (initial.Water || initial.Slow && (deployment || harbor));
            equipment = Pair(people, primary, money, preferNaval, fallback);
            route = equipment is { } first ? Check(first, out soldiers) : null;
            int preferred = building is null ? ResponseDays : PreferredDays(building);
            bool delayed = route is not null && route.Days > preferred && route.Days - initial.Days >= ReinforcementWindow;
            if (!triedOccupation && !fallback && !forces.Force.IsBarbarian && (route is null || delayed || wave.Miss(route.Days) > 0))
            {
                if (fastest is not null && fastest.SoldierCapacity >= soldiers && route is not null &&
                    (delayed || alternate is not null && wave.StillLate(route.Days, primary, alternate)))
                    alternate = fastest;
                // A different land formation can leave a different budget for the ship.
                var second = alternate is not null && alternate.Id != primary.Id
                    ? Pair(people, alternate, money, preferNaval, false) ?? basic : basic;
                if (second is { } other && other != equipment && Check(other, out uint amount) is { } alternative &&
                    (route is null || amount >= soldiers && (wave.Miss(alternative.Days) < wave.Miss(route.Days) ||
                        delayed && wave.Miss(alternative.Days) == wave.Miss(route.Days) &&
                        route.Days - alternative.Days >= ReinforcementWindow)))
                {
                    equipment = other;
                    soldiers = amount;
                    route = alternative;
                }
            }
        }
        if (route is null || equipment is not { } pair) return null;
        // The final formation may carry fewer troops, or a scheduled team may
        // find new soldiers at home on its actual departure turn.
        if (order.Kind == MilitaryOrderKind.AttackSettlement && source.Kind == SettlementKind.Facility &&
            !forces.Force.IsBarbarian && people.Length == forces.People(source.Id).Length &&
            !CanVacate(source, soldiers)) return null;
        var ordered = people.OrderByDescending(p => forces.Ability(p).War).ToArray();
        var formation = forces.Rules.Formations[pair.Land];
        int slots = formation.Positions.IsEmpty ? formation.OfficerCapacity : formation.Positions.Length;
        int start = forces.Force.IsBarbarian ? 0 : Math.Clamp(Math.Max(0, 85 - forces.Ability(ordered[0]).War) / 20, 0, Math.Max(0, slots - ordered.Length));
        var positions = ordered.Select((p, i) => (p.Id, Position: fallback && people.Length == 1 ? SupportPosition(formation) : formation.Positions.IsEmpty
            ? new FormationPosition(i, (BattleRank)Math.Min(2, (start + i) / 2))
            : formation.Positions[Math.Min(start + i, formation.Positions.Length - 1)]))
            .ToImmutableDictionary(p => p.Id, p => p.Position);
        if (!fallback)
        {
            int activeFormation = route.EndsOnWater && pair.Naval is int ship ? ship : pair.Land;
            selection.FitMartialTactics(people, tactics, forces.Rules.Formations[activeFormation], positions, target);
        }
        var command = (DeployUnitCommand)orders.Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, pair.Land, order)
            { NavalFormationId = pair.Naval, Tactics = tactics.ToImmutableDictionary(), Positions = positions, Waypoint = waypoint,
                DepartureDelayDays = Math.Clamp(delay, 0, MaxDepartureDelay), Policies = PoliciesFor(pair.Land), ConfirmAttack = order.IsAttack });
        return new(command, route, occupation);
    }

    private static FormationPosition SupportPosition(FormationRule formation)
    {
        if (formation.Positions.IsEmpty) return new(0, BattleRank.Middle);
        long center = (long)formation.Positions.Min(p => p.Column) + formation.Positions.Max(p => p.Column);
        return formation.Positions.OrderBy(p => Math.Abs(p.Row - (int)BattleRank.Middle))
            .ThenBy(p => Math.Abs(2L * p.Column - center)).ThenBy(p => p.Column).First();
    }

    // An occupiable site with no garrison falls on contact. Keep the planned troop count and
    // save the second route check for a normal attack if defenders can reach the site first.
    private (int Land, int? Naval)? OccupationPair(OfficerState[] people, FormationRule[] land,
        SettlementState target, Route initial, uint soldiers, long budget)
    {
        bool contested = target.OwnerId is not null || forces.World.Units.Any(u => u.OwnerId != forces.Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target.Id);
        var area = forces.Rules.SettlementArea(target);
        bool CanFight(FormationRule f) => f.Combat is not null && forces.Rules.CanAttackTarget(f.Attack, area, true);
        var fast = land.Where(f => f.SoldierCapacity >= soldiers && f.MovementBudget > 0 && !forces.IsSiege(f.Id) &&
                (!contested || !forces.HasRole(f.Id, AiFormationRole.March)) && CanFight(f))
            .MaxBy(f => (f.MovementBudget, -f.DeploymentCost, (long)f.Combat!.AgainstUnits + f.Combat.Defense));
        if (fast is null) return null;
        if (forces.Rules.BasicNavalFormationId is null) return (fast.Id, null);
        var ship = AvailableFormations(people, true, budget - fast.DeploymentCost)
            .Where(f => f.SoldierCapacity >= soldiers && forces.Rules.ValidFormationPair(fast.Id, f.Id) &&
                (f.Id == forces.Rules.BasicNavalFormationId || initial.Water && forces.Policy.NavalPriority.Contains(f.Id)) &&
                (!initial.EndsOnWater || CanFight(f)))
            .MaxBy(f => (f.MovementBudget, -f.DeploymentCost));
        return ship is null ? null : (fast.Id, ship.Id);
    }

    private bool Field(FormationRule f) => f.Combat is not null && !forces.IsSiege(f.Id) && !forces.HasRole(f.Id, AiFormationRole.March);

    private (FormationRule? Primary, FormationRule? Alternative, FormationRule? Fast, bool Escort) AttackFormations(FormationRule[] land,
        List<int> assigned, SettlementState building, Route route, bool harbor, AssaultWave wave, uint available)
    {
        FormationRule? Role(AiFormationRole role) => forces.Policy.Formations.TryGetValue(role, out int id)
            ? land.FirstOrDefault(f => f.Id == id) : null;
        var breach = Role(AiFormationRole.Elephant) ?? Role(AiFormationRole.Ram) ??
            Role(AiFormationRole.Catapult);
        if (!route.Obstacle && route.EndsOnWater)
            return (Role(AiFormationRole.March) ?? land.MaxBy(f => f.MovementBudget), null, null, false);

        bool breakWall = route.Obstacle;
        if (!breakWall && !(harbor && route.Slow) && breach is not null)
        {
            foreach (var unit in forces.World.Units)
                if (FieldUnit(unit) && unit.HasEnteredDailyCycle && forces.Breaching(unit.FormationId) &&
                    navigation.ProjectedOrder(unit) is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == building.Id)
                    breakWall = random.Percent((500 - building.Durability) / 5);
        }

        // A badly damaged wall can be a better objective than a large garrison.
        bool weakWall = building.Durability is > 0 and < 200 && building.Soldiers >= 10000;
        var assault = breakWall ? breach : null;
        if (assault is null && weakWall)
            assault = land.Where(f => forces.IsSiege(f.Id) && f.Combat is { } c && c.AgainstWalls > c.AgainstGarrison)
                .MaxBy(f => f.Combat!.AgainstWalls);
        bool priority = assault is not null;
        bool crossbow = assigned.Any(id => forces.Rules.Tactics[id].Category == 3);
        if (assault is null && (crossbow || assigned.Any(id => forces.Rules.Tactics[id].Category == 2)))
            assault = Role(AiFormationRole.SiegeTower) ?? Role(AiFormationRole.Catapult) ??
                Role(crossbow ? AiFormationRole.MixedRanged : AiFormationRole.Mobile);
        assault ??= land.MaxBy(f => f.Combat?.AgainstGarrison ?? 0);

        // A missed arrival window gets a fast alternative. Ordinary escorts only get a
        // bounded speed bonus, scaled to the formations available in this scenario.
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
                if (forces.Rules.Tactics[id] is { Effect: TacticEffect.Martial, Category: int category } tactic &&
                    forces.Rules.SupportsTactic(tactic, f, forces.Companion))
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
            (!forces.IsSiege(assault?.Id) || wave.Mix.Siege >= wave.ExpectedRelief &&
                wave.Mix.CanEscort(Math.Min(available, escort.SoldierCapacity), route.Days)))
            return (escort, assault, fast, true);
        return (assault, escort, fast, false);
    }

    internal long Cost(DeployUnitCommand command) => DeploymentCost((command.FormationId, command.NavalFormationId));

    internal long DeploymentCost((int Land, int? Naval) pair) => (long)forces.Rules.Formations[pair.Land].DeploymentCost +
        (pair.Naval is int ship ? forces.Rules.Formations[ship].DeploymentCost : 0);

    internal StrengthEstimate CommandStrength(SettlementState home, OfficerState[] officers,
        (int Land, int? Naval) pair, int slots, long money, long requested = long.MaxValue, bool followUp = false)
    {
        long cost = DeploymentCost(pair);
        uint capacity = forces.FormationCapacity(pair);
        int first = AttackSlots(forces.Force, slots);
        int count = (int)Math.Min(officers.Length - 1, followUp ? 2L * first : first);
        int interval = followUp && forces.Content.AiPolicy.WorkRules.TryGetValue(AiWork.Attack, out var rule)
            ? Math.Max(ReinforcementWindow, rule.PeriodDays) : ReinforcementWindow;
        long wave = 0, later = 0, strength = 0, spent = 0, commandable = 0;
        int teams = 0;
        for (int i = 0; i < officers.Length - 1 && strength < requested; i++)
        {
            long soldiers = Math.Min(capacity, forces.Capacity(officers[i]));
            if (soldiers < MinimumAttack(home)) break;
            commandable += soldiers;
            if (i >= count || money - spent < cost)
            {
                if (commandable >= requested) break;
                continue;
            }
            if (i < first) wave += soldiers;
            else later += soldiers;
            strength = wave + TimelyStrength(later, interval);
            spent += cost;
            teams++;
        }
        return new(wave, strength, teams, spent, commandable);
    }
}
