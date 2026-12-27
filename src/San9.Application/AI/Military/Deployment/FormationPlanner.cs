using System.Collections.Immutable;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Deployment;

internal sealed class FormationPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, TacticSelection selection, SiegeAssessment sieges)
{
    private FormationSelection Options { get; } = new(forces, selection, sieges);

    internal (int Land, int? Naval)? Survey(OfficerState[] ordered, long money) =>
        Options.Survey(ordered.Length == 1 ? new(ordered, []) : TeamSelection.Draft(ordered), money);

    internal bool CanVacate(SettlementState home, uint soldiers) =>
        home.Kind == SettlementKind.Facility && home.Soldiers == soldiers && !battlefield.ExpectsGarrison(home) &&
        !orders.IsAssemblyBase(home.Id);

    internal (bool Siege, AssaultPower Power) PreviewOpening(SettlementState home, OfficerState[] officers,
        SettlementState target, Route? route, long money, uint soldiers, long relief) =>
        Options.Opening(TeamSelection.Draft(officers), home, target, route, money, soldiers, relief);

    internal SiegePreview? PreviewSiege(SettlementState home, OfficerState[] officers,
        SettlementState target, long money, uint soldiers, int speed, int later)
    {
        var (plan, power) = Options.PreviewSiege(TeamSelection.Draft(officers, later), home, target, money, soldiers, speed);
        return plan is null ? null : new(plan.Pair, plan.Members, power);
    }

    internal ReturnMarch? Stage(SettlementState home, OfficerState[] officers, int later, OfficerState[] main,
        SettlementState stop, SettlementState target, long money, uint soldiers)
    {
        var draft = TeamSelection.Draft(officers, later);
        if (draft.Members.Length == 0 || forces.March is not { } march) return null;
        var members = draft.Members[0].Id == main[0].Id ? main :
            Options.StagingCrew(draft, home, target, money, soldiers, march);
        return members is null ? null : PlanReturn(home, stop, members, soldiers, money: money);
    }

    private TeamDraft AssaultTeam(SettlementState home, OfficerState[] officers, uint soldiers, long money,
        bool detachment, int remaining)
    {
        if (officers.Length < 2) return new([], []);
        if (remaining == 0 && officers.Length == 2 &&
            !forces.Force.IsBarbarian && officers.All(orders.Commitments.Free) &&
            CanVacate(home, soldiers) &&
            Options.Survey(new(officers, []), money) is { } both && forces.FormationCapacity(both) >= soldiers)
            return new(officers, []);
        if (!detachment) return TeamSelection.Draft(officers, remaining);
        // Keep the primary commander available when another officer can take the post alone.
        var leader = officers.Skip(1).Where(p => forces.Capacity(p) >= soldiers)
            .OrderBy(forces.Capacity).ThenByDescending(p => forces.Ability(p).Leadership)
            .FirstOrDefault(p => Survey([p], money) is { } pair && forces.FormationCapacity(pair) >= soldiers);
        return new([leader ?? officers[0]], []);
    }

    internal uint MarchCapacity(OfficerState[] members, (int Land, int? Naval) pair, long money)
    {
        var land = forces.Rules.Formations[pair.Land];
        var ship = pair.Naval is int id ? forces.Rules.Formations[id] : null;
        if (!Options.CanMarch(members, land, ship, money)) return 0;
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
            : Options.Loadout.Positions(members, formation);
        return orders.Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, march.Source.Id,
            members.Select(p => p.Id).ToImmutableArray(), march.Soldiers, march.Land,
            new(MilitaryOrderKind.Return, null, march.Destination))
        {
            NavalFormationId = march.Naval, Tactics = members.ToImmutableDictionary(p => p.Id, selection.MarchTactic),
            Positions = positions, Policies = MarchPolicies
        });
    }

    internal Sortie? Assault(SettlementState source, OfficerState[] officers, uint soldiers, SettlementState target,
        long money, AssaultWave wave, WorldPosition? waypoint, MarchRisk? risk, int remaining = 0)
    {
        var team = AssaultTeam(source, officers, soldiers, money, wave.Detachment, remaining);
        return team.Members.Length == 0 ? null :
            Combat(source, team, soldiers, money, building: target, wave: wave, waypoint: waypoint, risk: risk);
    }

    // A scheduled departure must reuse the exact crew reserved on the previous turn.
    internal Sortie? ResumeAssault(SettlementState source, OfficerState[] members, uint soldiers, SettlementState target,
        long money, AssaultWave wave, WorldPosition? waypoint) =>
        Combat(source, new(members, []), soldiers, money, building: target, wave: wave, waypoint: waypoint);

    internal Sortie? Pin(SettlementState source, OfficerState[] officers, uint soldiers, SettlementState target, long money) =>
        Combat(source, TeamSelection.Draft(officers), soldiers, money, building: target);

    internal Sortie? Intercept(SettlementState source, OfficerState[] people, uint soldiers, UnitState target,
        int delay, int before, int later, uint minimum)
    {
        // Interception requires arrival strictly before the deadline, including the wait.
        var wave = new AssaultWave(default, new(0, before - delay - 1), 0);
        var sortie = Combat(source, TeamSelection.Draft(people, later), soldiers, forces.Corps.Treasury.Money, target: target, delay: delay, wave: wave, minimum: minimum);
        return sortie is not null && wave.Miss(sortie.Route.Days) == 0 ? sortie : null;
    }

    private Sortie? Combat(SettlementState source, TeamDraft team, uint soldiers, long money,
        SettlementState? building = null, UnitState? target = null, int delay = 0,
        AssaultWave wave = default, WorldPosition? waypoint = null, uint minimum = 0, MarchRisk? risk = null)
    {
        var order = building is not null ? new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, building.Id)
            : InterceptOrder(target!);
        if (Options.Survey(team, money) is not { } basic) return null;
        var policies = forces.CombatPolicies;
        UnitPolicies PoliciesFor(CombatRole role) => role == CombatRole.Escort ? EscortPolicies : policies;
        Route? Approach((int Land, int? Naval) pair, uint troops, CombatRole role) => waypoint is { } via
            ? navigation.Via(source, pair.Land, pair.Naval, order, troops, via, PoliciesFor(role))
            : navigation.RouteFrom(source, pair.Land, pair.Naval, order, PoliciesFor(role), troops);
        var initial = Approach(basic, waypoint is null ? 1 : soldiers, CombatRole.Assault);
        if (initial is null) return null;
        var commander = forces.Governance.SelectCommander(team.Members, forces.Abilities)!;
        uint available = Math.Min(soldiers, forces.Capacity(commander));
        if (building is not null) minimum = MinimumAttack(source);
        Route? Check(FormationPlan plan, out uint amount)
        {
            amount = Math.Min(available, forces.FormationCapacity(plan.Pair));
            if (amount < minimum) return null;
            var path = Approach(plan.Pair, amount, plan.Mission.Role);
            return building is not null && path is { HostileBuilding: true } ? null : path;
        }

        // Keep the full crew, but avoid a slow siege train on the way past a defended position.
        bool raid = wave.Detachment || risk?.Strongest is { Guard: > 0 } &&
            building is { Soldiers: > 0 } && !forces.Fortified(building) &&
            wave.ExpectedRelief == 0 && building.Soldiers * 2L < available;
        FormationPlan? chosen = null;
        if (!forces.Force.IsBarbarian && !initial.Obstacle && building is { CanHostPersons: true } &&
            (building.Soldiers == 0 || raid) && building.Facility?.BuilderUnitId is null)
            chosen = Options.FastAssault(team, source, building, initial, available, money);
        bool triedFast = chosen is not null;
        var route = chosen is not null ? Check(chosen, out soldiers) : null;
        bool occupation = route is { Obstacle: false } && building is not null &&
            (building.OwnerId is null || battlefield.Defense(building, route.Days) == 0);
        bool fastAttack = raid && route is { Obstacle: false };
        if (!occupation && !fastAttack)
        {
            var (primary, alternate, fastest) = Options.Select(team, source, building, target, initial, wave, money, available, minimum);
            if (primary is null) return null;
            chosen = primary;
            route = Check(primary, out soldiers);
            int preferred = building is null ? ResponseDays : PreferredDays(building);
            bool incoming = target?.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } attack &&
                attack.SettlementId == source.Id;
            bool delayed = !incoming && route is not null && route.Days > preferred &&
                route.Days - initial.Days >= ReinforcementWindow;
            // A melee ship can have access to the far bank only. Reuse the same
            // second route check before sending a march formation ashore to fight.
            bool landfall = building is not null && primary.Mission.Water && route is { EndsOnWater: false };
            if (!triedFast && !forces.Force.IsBarbarian &&
                (route is null || delayed || landfall || wave.Miss(route.Days) > 0))
            {
                if (fastest is not null && forces.FormationCapacity(fastest.Pair) >= soldiers && route is not null &&
                    (delayed || alternate is not null && wave.StillLate(route.Days, primary.Land, alternate.Land)))
                    alternate = fastest;
                if (alternate is not null && alternate.Pair != primary.Pair && Check(alternate, out uint amount) is { } alternative &&
                    (route is null || amount >= soldiers && ImprovesRoute(wave, route, alternative, landfall, delayed)))
                {
                    chosen = alternate;
                    soldiers = amount;
                    route = alternative;
                }
            }
        }
        if (route is null || chosen is null) return null;
        var people = chosen.Members;
        // The final formation may carry fewer troops, or a scheduled team may
        // find new soldiers at home on its actual departure turn.
        if (building is not null && source.Kind == SettlementKind.Facility &&
            !forces.Force.IsBarbarian && people.Length == forces.People(source.Id).Length &&
            !CanVacate(source, soldiers)) return null;
        var kit = Options.Loadout.AtContact(chosen, route.EndsOnWater && chosen.Ship is not null);
        var command = orders.Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, chosen.Land.Id, order)
            { NavalFormationId = chosen.Ship?.Id, Tactics = kit.Tactics.ToImmutableDictionary(), Positions = kit.Positions, Waypoint = waypoint,
                DepartureDelayDays = Math.Clamp(delay, 0, MaxDepartureDelay), Policies = PoliciesFor(chosen.Mission.Role), ConfirmAttack = true });
        return new(command, route, occupation);
    }

    private static bool ImprovesRoute(AssaultWave wave, Route current, Route alternative, bool landfall, bool delayed)
    {
        int miss = wave.Miss(current.Days), next = wave.Miss(alternative.Days);
        if (next != miss) return next < miss;
        return landfall && alternative.EndsOnWater || delayed && current.Days - alternative.Days >= ReinforcementWindow;
    }

    private static FormationPosition SupportPosition(FormationRule formation)
    {
        if (formation.Positions.IsEmpty) return new(0, BattleRank.Middle);
        long center = (long)formation.Positions.Min(p => p.Column) + formation.Positions.Max(p => p.Column);
        return formation.Positions.OrderBy(p => Math.Abs(p.Row - (int)BattleRank.Middle))
            .ThenBy(p => Math.Abs(2L * p.Column - center)).ThenBy(p => p.Column).First();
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
