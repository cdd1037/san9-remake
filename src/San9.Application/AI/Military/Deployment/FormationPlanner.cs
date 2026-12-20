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

    internal (int Land, int? Naval)? AttackFormation(OfficerState commander)
    {
        if (!attackFormations.TryGetValue(commander.Id, out var pair))
            attackFormations[commander.Id] = pair = Basic([commander], forces.Corps.Treasury.Money);
        return pair;
    }

    internal (int Land, int? Naval)? Basic(OfficerState[] people, long money) =>
        Basic(people, money, AvailableFormations(people, false, money));

    private (int Land, int? Naval)? Basic(OfficerState[] people, long money, FormationRule[] land)
    {
        if (land.FirstOrDefault() is not { } choice) return null;
        int? ship = forces.Rules.BasicNavalFormationId;
        if (ship is int id && (!forces.Rules.ValidFormationPair(choice.Id, id) ||
            !Available(forces.Rules.Formations[id], people, money - choice.DeploymentCost)))
            ship = null;
        return (choice.Id, ship);
    }

    private bool Available(FormationRule formation, OfficerState[] people, long money) =>
        formation.Id != forces.Rules.UnformedFormationId && forces.Rules.CanSelectFormation(forces.Force, formation.Id) &&
        formation.DeploymentCost <= money && formation.OfficerCapacity >= people.Length &&
        (formation.RequiredTacticId is not int required || selection.HasTactic(people, required));

    private FormationRule[] AvailableFormations(OfficerState[] people, bool naval, long money) => forces.Rules.Formations.Values
        .Where(f => f.TravelMode == (naval ? TravelMode.Water : TravelMode.Land) && Available(f, people, money))
        .OrderBy(f => f.Id).ToArray();

    internal bool CanVacate(SettlementState home, uint soldiers) =>
        home.Kind == SettlementKind.Facility && home.Soldiers == soldiers && !battlefield.ExpectsGarrison(home) &&
        !orders.Campaigns.Any(c => c.BaseId == home.Id && c.Preparing);

    internal OfficerState[] AssaultTeam(SettlementState home, OfficerState[] officers, uint soldiers, long money, bool detachment,
        bool request, int remaining = 0)
    {
        // This changes only the deputy seat, never the number of available commanders.
        if (remaining == 0 && officers.Length == 2 &&
            !forces.Force.IsBarbarian && officers.All(orders.Commitments.Free) &&
            CanVacate(home, soldiers) &&
            Basic(officers, money: money) is { } both && forces.FormationCapacity(both) >= soldiers &&
            (forces.Rules.BasicNavalFormationId is null || both.Naval is not null))
            return officers;
        if (!detachment) return selection.AttackPeople(officers, request, remaining);
        // Keep the primary commander available when another officer can take the post alone.
        var leader = officers.Skip(1).Where(p => forces.Capacity(p) >= soldiers)
            .OrderBy(forces.Capacity).ThenByDescending(p => forces.Ability(p).Leadership)
            .FirstOrDefault(p => Basic([p], money: money) is { } pair && forces.FormationCapacity(pair) >= soldiers);
        return [leader ?? officers[0]];
    }

    private FormationRule? DeploymentFormation(FormationRule[] land, OfficerState[] people,
        List<int> assigned, UnitState? target)
    {
        FormationRule? Role(AiFormationRole role) => forces.Policy.Formations.TryGetValue(role, out int id)
            ? land.FirstOrDefault(f => f.Id == id) : null;
        if (forces.Force.IsBarbarian) return land.FirstOrDefault(f => !f.IsCommon);
        int infantry = 0, cavalry = 0, mounted = 0, crossbow = 0;
        foreach (int id in assigned)
            switch (forces.Rules.Tactics[id].Category)
            {
                case 0: infantry++; break;
                case 1: cavalry++; break;
                case 2: mounted++; break;
                case 3: crossbow++; break;
            }
        int ranged = mounted + crossbow, mobile = cavalry + mounted;
        int best = Math.Max(Math.Max(infantry, cavalry), Math.Max(ranged, mobile));
        // Preserve the tie order. A stronger opposing front rules out a cavalry charge.
        FormationRule? selected = null;
        if (best == 0) selected = Role(AiFormationRole.Defense);
        else if (cavalry == best && (target is null ||
            !target.MemberPositions.Values.Any(p => p.Rank == BattleRank.Front) ||
            target.MemberPositions.Keys.Max(id => forces.Abilities[id].War) < people.Max(p => forces.Ability(p).War)))
            selected = Role(AiFormationRole.Cavalry);
        if (selected is null && ranged == best) selected = Role(AiFormationRole.MixedRanged);
        if (selected is null && mobile == best) selected = Role(AiFormationRole.Mobile);
        if (selected is null && infantry == best)
            selected = Role(random.Next(2) == 0 ? AiFormationRole.Infantry : AiFormationRole.Envelopment);
        return selected ?? land.MaxBy(f => f.Combat is { } profile ? (long)profile.AgainstUnits + profile.Defense : 0);
    }

    private (int Land, int? Naval)? Pair(OfficerState[] people, FormationRule selected, long budget,
        bool preferNaval)
    {
        var water = AvailableFormations(people, true, budget - selected.DeploymentCost)
            .Where(f => forces.Rules.ValidFormationPair(selected.Id, f.Id)).ToArray();
        int? naval = forces.Force.IsBarbarian ? water.FirstOrDefault(f => !f.IsCommon)?.Id : preferNaval
            ? forces.Policy.NavalPriority.Select(id => water.FirstOrDefault(f => f.Id == id)).OfType<FormationRule>().FirstOrDefault()?.Id : null;
        if (!forces.Force.IsBarbarian) naval ??= water.FirstOrDefault(f => f.Id == forces.Rules.BasicNavalFormationId)?.Id;
        return naval is null && forces.Rules.BasicNavalFormationId is not null ? null : (selected.Id, naval);
    }

    internal uint MarchCapacity(OfficerState[] members, (int Land, int? Naval) pair, long money)
    {
        var land = forces.Rules.Formations[pair.Land];
        if (!Available(land, members, money) ||
            pair.Naval is int ship && !Available(forces.Rules.Formations[ship], members, money - land.DeploymentCost)) return 0;
        var commander = members.Length == 1 ? members[0] : forces.Governance.SelectCommander(members, forces.Abilities)!;
        return Math.Min(forces.Capacity(commander), forces.FormationCapacity(pair));
    }

    internal ReturnMarch? PlanReturn(SettlementState source, SettlementState destination, OfficerState[] members,
        uint soldiers, int deadline = int.MaxValue, long? money = null)
    {
        if (forces.March is not { } pair ||
            navigation.TravelEstimate(source, destination, pair) > deadline) return null;
        soldiers = Math.Min(soldiers, MarchCapacity(members, pair, money ?? forces.Corps.Treasury.Money));
        if (soldiers == 0) return null;
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, destination.Id);
        return navigation.RouteFrom(source, pair.Land, pair.Naval, order, MarchPolicies, soldiers) is
            { Obstacle: false, HostileBuilding: false } route && route.Days <= deadline
            ? new(source, destination.Id, members, soldiers, pair.Land, pair.Naval, route) : null;
    }

    internal DeployUnitCommand ReturnCommand(ReturnMarch march)
    {
        var members = march.Members;
        var formation = forces.Rules.Formations[march.Land];
        var positions = members.Length == 1
            ? ImmutableDictionary<int, FormationPosition>.Empty.Add(members[0].Id, SupportPosition(formation))
            : Positions(members, formation);
        return orders.Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, march.Source.Id,
            members.Select(p => p.Id).ToImmutableArray(), march.Soldiers, march.Land,
            new(MilitaryOrderKind.Return, null, march.Destination))
        {
            NavalFormationId = march.Naval, Tactics = members.ToImmutableDictionary(p => p.Id, selection.MarchTactic),
            Positions = positions, Policies = MarchPolicies
        });
    }

    internal Sortie? Assault(SettlementState source, OfficerState[] people, uint soldiers, SettlementState target,
        long money, AssaultWave wave = default, WorldPosition? waypoint = null) =>
        Combat(source, people, soldiers, money, building: target, wave: wave, waypoint: waypoint);

    internal Sortie? Intercept(SettlementState source, OfficerState[] people, uint soldiers, UnitState target,
        int delay, int before)
    {
        // Interception requires arrival strictly before the deadline, including the wait.
        var wave = new AssaultWave(default, new(0, before - delay - 1), 0);
        var sortie = Combat(source, people, soldiers, forces.Corps.Treasury.Money, target: target, delay: delay, wave: wave);
        return sortie is not null && wave.Miss(sortie.Route.Days) == 0 ? sortie : null;
    }

    private Sortie? Combat(SettlementState source, OfficerState[] people, uint soldiers, long money,
        SettlementState? building = null, UnitState? target = null, int delay = 0,
        AssaultWave wave = default, WorldPosition? waypoint = null)
    {
        var order = building is not null ? new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, building.Id)
            : InterceptOrder(target!);
        var land = AvailableFormations(people, false, money);
        if (Basic(people, money, land) is not { } basic) return null;
        var policies = forces.CombatPolicies;
        bool escort = false;
        // Enemy occupancy depends on the policy, including when checking a faster alternative.
        UnitPolicies PoliciesFor(int landId) => escort && Field(forces.Rules.Formations[landId])
            ? policies with { AttackApproachingEnemies = true } : policies;
        Route? Approach(int landId, int? ship, uint troops) => waypoint is { } via
            ? navigation.Via(source, landId, ship, order, troops, via, PoliciesFor(landId))
            : navigation.RouteFrom(source, landId, ship, order, PoliciesFor(landId), troops);
        var initial = Approach(basic.Land, basic.Naval, waypoint is null ? 1 : soldiers);
        if (initial is null) return null;
        bool harbor = building is not null && forces.Rules.TryPlace(building, out var place) &&
            place.FacilityTypeId is int type && forces.Rules.Facilities[type].IsHarbor;
        var tactics = new Dictionary<int, int?>();
        var assigned = new List<int>();
        foreach (var p in people)
        {
            int? tactic = selection.CombatTactic(p, assigned, target, initial.Slow, harbor || initial.EndsOnWater);
            tactics.Add(p.Id, tactic); if (tactic is int id) assigned.Add(id);
        }
        var commander = forces.Governance.SelectCommander(people, forces.Abilities)!;
        uint available = Math.Min(soldiers, forces.Capacity(commander));
        uint minimum = building is null ? MinimumInterception : MinimumAttack(source);
        Route? Check((int Land, int? Naval) formations, out uint amount)
        {
            amount = Math.Min(available, forces.FormationCapacity(formations));
            if (amount < minimum || formations.Naval is null && forces.Rules.BasicNavalFormationId is not null) return null;
            var path = Approach(formations.Land, formations.Naval, amount);
            return building is not null && path is { HostileBuilding: true } ? null : path;
        }
        var equipment = !forces.Force.IsBarbarian && !initial.Obstacle &&
            building is { CanHostPersons: true } && (building.Soldiers == 0 || wave.Detachment) && building.Facility?.BuilderUnitId is null
            ? OccupationPair(people, land, building, initial, available, money) : null;
        bool triedOccupation = equipment.HasValue;
        var route = equipment is { } fast ? Check(fast, out soldiers) : null;
        bool occupation = route is { Obstacle: false } && building is not null &&
            (building.OwnerId is null || battlefield.Defense(building, route.Days) == 0);
        bool lightAttack = wave.Detachment && route is { Obstacle: false };
        if (!occupation && !lightAttack)
        {
            (var primary, var alternate, var fastest, escort) = !forces.Force.IsBarbarian && building is not null
                ? AttackFormations(land, assigned, building, initial, harbor, wave, available)
                : (DeploymentFormation(land, people, assigned, target), null, null, false);
            if (primary is null) return null;
            bool preferNaval = initial.Water || initial.Slow && (target is not null || harbor);
            equipment = Pair(people, primary, money, preferNaval);
            route = equipment is { } first ? Check(first, out soldiers) : null;
            int preferred = building is null ? ResponseDays : PreferredDays(building);
            bool delayed = route is not null && route.Days > preferred && route.Days - initial.Days >= ReinforcementWindow;
            if (!triedOccupation && !forces.Force.IsBarbarian && (route is null || delayed || wave.Miss(route.Days) > 0))
            {
                if (fastest is not null && fastest.SoldierCapacity >= soldiers && route is not null &&
                    (delayed || alternate is not null && wave.StillLate(route.Days, primary, alternate)))
                    alternate = fastest;
                // A different land formation can leave a different budget for the ship.
                var second = alternate is not null && alternate.Id != primary.Id
                    ? Pair(people, alternate, money, preferNaval) ?? basic : basic;
                if (second != equipment && Check(second, out uint amount) is { } alternative &&
                    (route is null || amount >= soldiers && (wave.Miss(alternative.Days) < wave.Miss(route.Days) ||
                        delayed && wave.Miss(alternative.Days) == wave.Miss(route.Days) &&
                        route.Days - alternative.Days >= ReinforcementWindow)))
                {
                    equipment = second;
                    soldiers = amount;
                    route = alternative;
                }
            }
        }
        if (route is null || equipment is not { } pair) return null;
        // The final formation may carry fewer troops, or a scheduled team may
        // find new soldiers at home on its actual departure turn.
        if (building is not null && source.Kind == SettlementKind.Facility &&
            !forces.Force.IsBarbarian && people.Length == forces.People(source.Id).Length &&
            !CanVacate(source, soldiers)) return null;
        var positions = Positions(people, forces.Rules.Formations[pair.Land]);
        int activeFormation = route.EndsOnWater && pair.Naval is int ship ? ship : pair.Land;
        selection.FitMartialTactics(people, tactics, forces.Rules.Formations[activeFormation], positions, target);
        var command = orders.Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, pair.Land, order)
            { NavalFormationId = pair.Naval, Tactics = tactics.ToImmutableDictionary(), Positions = positions, Waypoint = waypoint,
                DepartureDelayDays = Math.Clamp(delay, 0, MaxDepartureDelay), Policies = PoliciesFor(pair.Land), ConfirmAttack = true });
        return new(command, route, occupation);
    }

    private ImmutableDictionary<int, FormationPosition> Positions(OfficerState[] people, FormationRule formation)
    {
        var ordered = people.OrderByDescending(p => forces.Ability(p).War).ToArray();
        int slots = formation.Positions.IsEmpty ? formation.OfficerCapacity : formation.Positions.Length;
        int start = forces.Force.IsBarbarian ? 0 :
            Math.Clamp((85 - forces.Ability(ordered[0]).War) / 20, 0, Math.Max(0, slots - ordered.Length));
        return ordered.Select((p, i) => (p.Id, Position: formation.Positions.IsEmpty
            ? new FormationPosition(i, (BattleRank)Math.Min(2, (start + i) / 2))
            : formation.Positions[Math.Min(start + i, formation.Positions.Length - 1)]))
            .ToImmutableDictionary(p => p.Id, p => p.Position);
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
        var assault = breakWall ? breach : null;
        if (assault is null && WeakWall(building))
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
