using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Deployment;

internal readonly record struct FormationOptions(FormationPlan? Primary, FormationPlan? Alternative = null, FormationPlan? Fast = null);

// Compare complete crews without opening a route or advancing the planner's random stream.
internal sealed class FormationSelection(CorpsForces forces, TacticSelection tactics, SiegeAssessment sieges)
{
    internal CombatLoadout Loadout { get; } = new(forces, tactics);
    private readonly TeamSelection teams = new(forces, tactics);
    private readonly FormationEvaluation evaluation = new(forces, sieges);

    private bool Eligible(FormationRule formation, long money, uint soldiers) =>
        formation.Id != forces.Rules.UnformedFormationId && formation.MovementBudget > 0 &&
        formation.SoldierCapacity >= soldiers && formation.DeploymentCost <= money &&
        forces.Rules.CanSelectFormation(forces.Force, formation.Id);

    private FormationRule[]? land;
    private FormationRule?[]? ships;
    private FormationRule[] Land => land ??= forces.Rules.Formations.Values
        .Where(f => f.TravelMode == TravelMode.Land && f.Combat is not null).OrderBy(f => f.Id).ToArray();
    private FormationRule? BasicShip => forces.Rules.BasicNavalFormationId is int id ? forces.Rules.Formations[id] : null;

    // The roster belongs to this force. Funding and the officers able to supply
    // each technology are checked again for every column.
    private FormationRule?[] Ships => ships ??= ShipCandidates().ToArray();

    private IEnumerable<FormationRule?> ShipCandidates()
    {
        var rules = forces.Rules;
        if (forces.Force.IsBarbarian)
        {
            foreach (var f in rules.Formations.Values.Where(f => f.TravelMode == TravelMode.Water && !f.IsCommon).OrderBy(f => f.Id))
                yield return f;
            if (rules.BasicNavalFormationId is null) yield return null;
            yield break;
        }
        foreach (int id in forces.Policy.NavalPriority)
            yield return rules.Formations[id];
        if (rules.BasicNavalFormationId is not int basic) yield return null;
        else if (!forces.Policy.NavalPriority.Contains(basic)) yield return rules.Formations[basic];
    }

    private bool CanPair(TeamDraft draft, FormationRule land, FormationRule? ship, long money, uint minimum) =>
        (ship is null || Eligible(ship, money - land.DeploymentCost, minimum)) &&
        forces.Rules.ValidFormationPair(land.Id, ship?.Id) && teams.CanStaff(draft, land, ship);

    internal bool CanMarch(OfficerState[] members, FormationRule land, FormationRule? ship, long money) =>
        Eligible(land, money, 1) && CanPair(new(members, []), land, ship, money, 1);

    // A survey estimates capacity and an approach. It does not decide which formation will fight.
    internal (int Land, int? Naval)? Survey(TeamDraft draft, long money)
    {
        if (draft.Members.Length == 0) return null;
        int? basic = forces.Rules.BasicNavalFormationId;
        (int Land, int? Naval)? best = null;
        (uint Capacity, long Cost, bool Basic, bool Tactics, int Speed, int Id) priority = default;
        foreach (var f in Land)
        {
            if (f.Attack is null || !Eligible(f, money, 1) || forces.Force.IsBarbarian && f.IsCommon) continue;
            bool tactics = f.Tactics is not null && Field(f);
            foreach (var ship in Ships)
            {
                var key = (Math.Min(f.SoldierCapacity, ship?.SoldierCapacity ?? uint.MaxValue),
                    -(long)f.DeploymentCost - (ship?.DeploymentCost ?? 0), ship?.Id == basic,
                    tactics, f.MovementBudget, -f.Id);
                if (best is not null && key.CompareTo(priority) <= 0 || !CanPair(draft, f, ship, money, 1)) continue;
                (best, priority) = ((f.Id, ship?.Id), key);
            }
        }
        return best;
    }

    private FormationOptions Assemble(TeamDraft draft, Engagement mission, FormationRule land,
        long money, uint minimum, bool water, uint soldiers, MapOccupancy area, Func<FormationPlan, long>? score = null)
    {
        if (!Eligible(land, money, minimum)) return default;
        var rules = forces.Rules;
        FormationPlan? Build(FormationRule? ship) => teams.Crew(draft, land, ship, mission) is { } members
            ? Loadout.Prepare(members, land, ship, mission) : null;

        uint requested = Math.Min(soldiers, land.SoldierCapacity);
        if (!water && !forces.Force.IsBarbarian)
        {
            var basic = BasicShip;
            if ((basic is null || basic.SoldierCapacity >= requested) && CanPair(draft, land, basic, money, minimum))
                return new(Build(basic));
        }
        FormationPlan? best = null, alternative = null;
        FormationRule? choice = null;
        (uint Capacity, long Score, int Speed, int Cost) priority = default, second = default;
        foreach (var ship in Ships)
        {
            if (mission.Water && (ship?.Combat is null ||
                !rules.CanAttackTarget(ship.Attack, area, mission.Enemy is null))) continue;
            uint capacity = Math.Min(requested, ship?.SoldierCapacity ?? uint.MaxValue);
            if (capacity < priority.Capacity || !CanPair(draft, land, ship, money, minimum)) continue;
            // A crossing needs a carrier. Only combat on water warrants drafting
            // and scoring an entire crew for every candidate ship.
            FormationPlan? plan = null;
            long value = 0;
            if (mission.Water && score is not null)
            {
                plan = Build(ship);
                if (plan is null) continue;
                value = score(plan);
            }
            var key = (capacity, value, water ? ship?.MovementBudget ?? 0 : 0, -(ship?.DeploymentCost ?? 0));
            if (priority.Capacity == 0 || key.CompareTo(priority) > 0)
            {
                (alternative, second) = (best, priority);
                (choice, best, priority) = (ship, plan, key);
            }
            else if (plan is not null && (alternative is null || key.CompareTo(second) > 0))
                (alternative, second) = (plan, key);
        }
        return priority.Capacity == 0 ? default : new(best ?? Build(choice), alternative);
    }

    // An undefended post falls on contact. Try the fastest legal pair without
    // trading away any troops or committing the crew until both technologies fit.
    internal FormationPlan? Occupation(TeamDraft draft, SettlementState source, SettlementState target,
        Route route, uint soldiers, long money)
    {
        bool contested = target.OwnerId is not null || forces.World.Units.Any(u => u.OwnerId != forces.Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == target.Id);
        var area = forces.Rules.SettlementArea(target);
        // A fast detachment still has to attack a garrison. Only an empty post
        // leaves a possible field encounter as the primary fight.
        var mission = target.Soldiers == 0
            ? new Engagement(CombatRole.Occupy, forces.Rules.Place(target).Position,
                new TacticDefense(soldiers, source.Morale), Water: route.EndsOnWater)
            : tactics.Against(target) with { Water = route.EndsOnWater };
        var options = Land.Where(f => !forces.IsSiege(f.Id) && (!contested || !forces.HasRole(f.Id, AiFormationRole.March)) &&
            forces.Rules.CanAttackTarget(f.Attack, area, true))
            .OrderByDescending(f => f.MovementBudget).ThenBy(f => f.DeploymentCost)
            .ThenByDescending(f => (long)f.Combat!.AgainstUnits + f.Combat.Defense).ThenBy(f => f.Id);
        foreach (var land in options)
            if (Assemble(draft, mission, land, money, soldiers, route.Water, soldiers, area).Primary is { } plan) return plan;
        return null;
    }

    internal OfficerState[]? StagingCrew(TeamDraft draft, SettlementState source, SettlementState target,
        long money, uint soldiers, (int Land, int? Naval) march) =>
        PreviewSiege(draft, source, target, money, soldiers).Plan?.Members ??
        teams.Crew(draft, forces.Rules.Formations[march.Land],
            march.Naval is int ship ? forces.Rules.Formations[ship] : null, tactics.Against(target));

    private IEnumerable<FormationPlan> SiegePlans(TeamDraft draft, Engagement mission, SettlementState target,
        long money, uint soldiers, bool water)
    {
        var area = forces.Rules.SettlementArea(target);
        foreach (var f in Land)
            if (forces.IsSiege(f.Id) && forces.Rules.CanAttackTarget(f.Attack, area, true) &&
                Assemble(draft, mission, f, money, soldiers, water, soldiers, area).Primary is { } plan) yield return plan;
    }

    internal (FormationPlan? Plan, AssaultPower Power) PreviewSiege(TeamDraft draft, SettlementState source,
        SettlementState target, long money, uint soldiers, int speed = int.MaxValue, long relief = 0) =>
        BestSiege(draft, source, target, money, soldiers, forces.Rules.Place(target).Position, relief, speed: speed);

    private (FormationPlan? Plan, AssaultPower Power) BestSiege(TeamDraft draft, SettlementState source, SettlementState target,
        long money, uint soldiers, WorldPosition approach, long relief = 0, bool water = false,
        bool obstacle = false, int speed = int.MaxValue)
    {
        if (draft.Members.Length == 0) return default;
        var mission = tactics.Against(target);
        (FormationPlan? Plan, AssaultPower Power) best = default;
        (int Wall, long Score, int Cost, int Id) priority = default;
        foreach (var plan in SiegePlans(draft, mission, target, money, soldiers, water))
        {
            var f = plan.Land;
            if (f.MovementBudget >= speed) continue;
            int wall = obstacle && f.Attack!.DamagesWalls ? f.Combat!.AgainstWalls : 0;
            var power = evaluation.Assault(plan, source, target, soldiers, relief, approach);
            var key = (wall, power.Score, -f.DeploymentCost, -f.Id);
            if (best.Plan is null || key.CompareTo(priority) > 0) (best, priority) = ((plan, power), key);
        }
        return best;
    }

    private bool Field(FormationRule formation) => !forces.IsSiege(formation.Id) &&
        (!forces.HasRole(formation.Id, AiFormationRole.March) || forces.HasRole(formation.Id, AiFormationRole.Defense));

    internal (bool Siege, AssaultPower Power) Opening(TeamDraft draft, SettlementState source,
        SettlementState target, Route? route, long money, uint soldiers, long relief)
    {
        if (soldiers == 0 || draft.Members.Length == 0) return default;
        if (route is null)
        {
            var preview = PreviewSiege(draft, source, target, money, soldiers, relief: relief);
            return (preview.Plan is not null, preview.Power);
        }
        var options = Select(draft, source, target, null, route, new(default, default, relief), money, soldiers, soldiers);
        if (options.Primary is not { } plan) return default;
        var approach = route.CellCount > 0 ? MapCoordinates.Center(route.Cells[^1]) : plan.Mission.Position;
        bool siege = !route.EndsOnWater && (forces.IsSiege(plan.Land.Id) || forces.IsSiege(options.Alternative?.Land.Id));
        return (siege, evaluation.Assault(plan, source, target, soldiers, relief, approach));
    }

    internal FormationOptions Select(TeamDraft draft, SettlementState source, SettlementState? building,
        UnitState? enemy, Route route, AssaultWave wave, long money, uint soldiers, uint minimum)
    {
        var rules = forces.Rules;
        var area = building is not null ? rules.SettlementArea(building) :
            new MapOccupancy(enemy!.Position, rules.UnitFootprint(enemy));
        bool naval = route.EndsOnWater && !route.Obstacle && rules.BasicNavalFormationId is not null;
        var mission = enemy is not null
            ? tactics.Against(enemy) with
            {
                Water = naval,
                ArrivalMorale = source.Morale - (forces.Force.IsBarbarian ? 0 : MarchMoraleLoss(route.Days))
            }
            : tactics.Against(building!) with { Water = naval };
        var approach = route.CellCount > 0 ? MapCoordinates.Center(route.Cells[^1]) : area.Position;
        int approachDays = enemy is null ? 0 : sieges.SiegeApproachDays(source, enemy);
        long Score(FormationPlan plan) => plan.Mission.Field
            ? evaluation.Field(plan, source, soldiers, approachDays)
            : evaluation.Assault(plan, source, building!, soldiers, wave.ExpectedRelief, approach).Score;

        // A moving target may reach the shore before contact. Only a fixed naval
        // objective lets us pick the land formation purely for the march.
        if (forces.Force.IsBarbarian || naval && building is not null)
        {
            var options = forces.Force.IsBarbarian ? Land.Where(f => !f.IsCommon) :
                Land.OrderByDescending(f => forces.March?.Land == f.Id).ThenByDescending(f => f.MovementBudget);
            foreach (var f in options)
            {
                if (!naval && !rules.CanAttackTarget(f.Attack, area, building is not null)) continue;
                var plans = Assemble(draft, mission, f, money, minimum, route.Water || naval, soldiers, area, Score);
                if (plans.Primary is not null) return plans;
            }
            return default;
        }

        var (siege, siegePower) = building is null ? default : BestSiege(draft, source, building,
            money, soldiers, approach, wave.ExpectedRelief, route.Water, route.Obstacle);
        if (building is not null && !route.Obstacle && wave.Mix.Siege > 0 &&
            (siege is null || wave.Mix.Siege >= wave.ExpectedRelief && wave.Mix.CanEscort(soldiers, route.Days)))
            mission = mission with { Role = CombatRole.Escort };

        FormationPlan? best = null, fast = null, fallback = null;
        long bestScore = long.MinValue, fastScore = long.MinValue;
        foreach (var formation in Land)
        {
            if (forces.IsSiege(formation.Id) || !naval &&
                !rules.CanAttackTarget(formation.Attack, area, building is not null)) continue;
            var plan = Assemble(draft, mission, formation, money, minimum, route.Water || naval, soldiers, area, Score).Primary;
            if (plan is null) continue;
            if (!Field(formation))
            {
                fallback = plan;
                continue;
            }
            long score = Score(plan);
            if (fast is null || formation.MovementBudget > fast.Land.MovementBudget ||
                formation.MovementBudget == fast.Land.MovementBudget && score > fastScore)
                (fast, fastScore) = (plan, score);
            if (score > bestScore || score == bestScore && mission.Main &&
                formation.Combat!.AgainstGarrison > best?.Land.Combat!.AgainstGarrison) (best, bestScore) = (plan, score);
        }
        best ??= fallback;
        // Builders have a hard arrival deadline. Don't trade a field formation for
        // marching speed just to reach the current position of an incoming enemy.
        if (enemy?.EffectiveOrder?.Kind == MilitaryOrderKind.Construct && fallback is not null &&
            (fast is null || fallback.Land.MovementBudget > fast.Land.MovementBudget))
            fast = fallback;
        if (siege is null || best is not null && !route.Obstacle &&
            (mission.Role == CombatRole.Escort || bestScore > siegePower.Score)) return new(best, siege ?? fast, fast);
        return new(siege, best, fast);
    }
}
