using System.Collections.Immutable;
using San9.Application.AI.Domestic;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Application.Diagnostics;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

internal sealed class CorpsForces(SimulationEngine engine, ScenarioInitialState content, MilitaryRulebook rules,
    ScenarioRules scenarioRules, TurnPlanningContext planning, int corpsId, DomesticProjection? projection)
{
    private ImmutableDictionary<int, OfficerAbilities>? abilities;
    private CorpsState? currentCorps;
    private ForceState? currentForce;
    private SettlementState[]? places;
    private SettlementState[]? workSources;
    private Dictionary<int, OfficerState[]>? people;
    private HashSet<int>? travelers;
    private readonly Dictionary<int, OfficerState[]> commandersByPlace = [];
    private readonly Dictionary<int, bool> opponents = [];
    internal AttackTrial? Trial => planning.Trial is { } trial && trial.ForceId == Owner ? trial : null;
    internal AttackDiagnostics? Diagnostics => planning.Diagnostics is { } trace && trace.ForceId == Owner ? trace : null;
    internal int CorpsId => corpsId;
    internal MilitaryRulebook Rules => rules;
    internal (int Land, int? Naval)? March { get; } = MarchFormation(rules, content.AiPolicy.Military);

    internal bool CanSelect(ForceState force, (int Land, int? Naval) pair) =>
        rules.CanSelectFormation(force, pair.Land) &&
        (pair.Naval is not int ship || rules.CanSelectFormation(force, ship));

    internal ScenarioInitialState Content => content;
    internal CompanionSettings Companion => engine.Companion;
    internal UnitState? GetUnit(int id) => engine.GetUnit(id);
    internal SettlementState? GetSettlement(int id) => engine.GetSettlement(id);
    internal OfficerState? GetOfficer(int id) => engine.GetOfficer(id);
    internal bool CanStartSettlementWork(int id) => engine.CanStartSettlementWork(id);

    internal void Invalidate(MilitaryChanges changes)
    {
        workSources = null;
        commandersByPlace.Clear();
        if (changes.Tasks || changes.Owner) travelers = null;
        if (changes.Officers || changes.Treasures) abilities = null;
        if (changes.Diplomacy || changes.Owner) opponents.Clear();
        if (changes.Corps) currentCorps = null;
        if (changes.Diplomacy || changes.Corps) currentForce = null;
        if (changes.Places || changes.Corps) places = null;
        if (changes.Officers || changes.Corps || changes.Tasks) people = null;
    }

    internal WorldSnapshot World => engine.Snapshot;
    internal AttackRequestState? AttackRequest => World.Simulation.AttackRequests
        .FirstOrDefault(r => r.RequestedForceId == Owner && r.RemainingXun > 0);
    internal bool CanSchedule(AiWork work) => content.AiPolicy.WorkRules[work].AvailableTo(Corps.IsRoot, Force.IsBarbarian);
    internal DomesticProjection Economy => projection ??= new(engine, content, corpsId, Geography, CanSchedule(AiWork.Recruit));
    internal long OffensiveFunds => Force.IsBarbarian ? Corps.Treasury.Money : Economy.Budget().Spendable;
    internal bool Advanced => World.Simulation.NewGame.Difficulty == GameDifficulty.Advanced;
    internal CorpsState Corps => currentCorps ??= engine.GetCorps(corpsId) ??
        throw new InvalidOperationException("Missing planning corps.");
    internal int Owner => Corps.OwnerId;
    internal ForceState Force => currentForce ??= World.Forces.Single(f => f.Id == Owner);
    internal MilitaryAiDefinition Policy => content.AiPolicy.Military;
    internal GovernanceRulebook Governance => scenarioRules.Governance;
    internal TreasureRulebook Treasures => scenarioRules.Treasures;
    internal IReadOnlySet<int> Travelers => travelers ??= Staffing.Traveling(World, Owner);
    internal StrategicGeography Geography => planning.Get(World);
    internal ImmutableDictionary<int, OfficerAbilities> Abilities => abilities ??= engine.GetAbilities(World);

    internal bool Direct(SettlementState s) => s.OwnerId == Owner && Corps.Includes(s.CorpsId);

    internal bool Direct(UnitState u) => u.OwnerId == Owner && Corps.Includes(u.CorpsId);

    internal IEnumerable<UnitState> Recallable(bool protectOrders) => World.Units.Where(u =>
        Direct(u) && u.HasEnteredDailyCycle && CanContribute(u) && (!protectOrders || !u.CommandedThisXun));

    internal bool DeploymentCandidate(UnitState u) => Active(u) && (Advanced || u.HasEnteredDailyCycle);

    internal SettlementState[] Places => places ??=
        World.Settlements.Where(s => Direct(s) && CanReceive(s)).ToArray();

    // Ordinary automatic work uses queried normal status; defensive deployment has its own raw-state gate.
    internal SettlementState[] WorkSources => workSources ??=
        Places.Where(s => engine.CanStartSettlementWork(s.Id)).ToArray();

    internal OfficerState[] People(int home)
    {
        if (people is null)
        {
            var busy = World.Simulation.Tasks.Where(t => t.ForceId == Owner).Select(t => t.OfficerId).ToHashSet();
            people = World.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == Owner &&
                p.SettlementId is not null && p.UnitId is null && !p.Acted && !busy.Contains(p.Id))
                .GroupBy(p => p.SettlementId!.Value).ToDictionary(g => g.Key, g => g.ToArray());
        }
        return people.GetValueOrDefault(home, []);
    }

    internal OfficerAbilities Ability(OfficerState p) => Abilities[p.Id];

    internal OfficerState[] Commanders(IEnumerable<OfficerState> people) => Governance.OrderCommanders(people, Abilities).ToArray();

    internal OfficerState[] CommandersAt(int home)
    {
        if (!commandersByPlace.TryGetValue(home, out var ordered))
            commandersByPlace[home] = ordered = Commanders(People(home));
        return ordered;
    }

    internal uint Capacity(OfficerState p) => CommanderCapacity.Read(Force, p, Governance);

    internal uint FormationCapacity((int Land, int? Naval) pair)
    {
        uint land = Rules.Formations[pair.Land].SoldierCapacity;
        return pair.Naval is int ship ? Math.Min(land, Rules.Formations[ship].SoldierCapacity) : land;
    }

    internal int City(int place) => content.RegionCityIds.GetValueOrDefault(place, place);

    internal bool StrategicOpponent(int id)
    {
        if (!opponents.TryGetValue(id, out bool result))
            opponents[id] = result = StrategyPlanner.IsOpponent(World, Owner, id);
        return result;
    }

    internal bool Opponent(int? owner) => owner is int id && id != Owner &&
        (StrategicOpponent(id) || World.Forces.Any(f => f.Id == id && f.IsBarbarian && !f.IsEliminated && !f.IsDormant));

    internal bool PlayerOpponent(int? owner) => owner is int id && !Force.IsBarbarian &&
        AiPermissions.PlayerForce(World, id) && !AiPermissions.PlayerForce(World, Owner) && StrategicOpponent(id);

    internal bool Target(SettlementState s) => !s.IsDormant && !s.IsDestroyed && s.OwnerId != Owner &&
        (s.OwnerId is null || StrategicOpponent(s.OwnerId.Value));

    internal bool Fortified(SettlementState s) => s.Kind == SettlementKind.City ||
        rules.TryPlace(s, out var p) && p.FacilityTypeId is int type && Policy.FortifiedFacilityIds.Contains(type);

    internal bool HarborStronghold(SettlementState place, ForceState force) => place.Kind == SettlementKind.Facility &&
        Policy.HarborReliefTacticId is int tactic && force.ProvidedTactics.Contains(tactic) &&
        rules.TryPlace(place, out var p) && p.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;

    internal bool CanReinforce(SettlementState place, ForceState force) =>
        Fortified(place) || HarborStronghold(place, force);

    internal long BuildingReserve(SettlementState s)
    {
        if (!Geography.Frontier(s.Id, Owner)) return 0;
        long amount = s.Kind == SettlementKind.City ? Policy.FrontierCityReserve : rules.TryPlace(s, out var place) &&
            place.FacilityTypeId is int type ? Policy.FrontierFacilityReserves.GetValueOrDefault(type) : 0;
        return (Math.Min(150000, amount) + 2499) / 2500 * 2500;
    }

    internal UnitPolicies CombatPolicies => Force.IsBarbarian ? new(true, true, true, false) : new(false, false, true, true);

    internal bool HasRole(int? formation, AiFormationRole role) =>
        Policy.Formations.TryGetValue(role, out int id) && formation == id;

    internal bool Breaching(int? id) => HasRole(id, AiFormationRole.Elephant) || HasRole(id, AiFormationRole.Ram);

    internal bool IsSiege(int? id, bool endsOnWater = false) => !endsOnWater &&
        (Breaching(id) || HasRole(id, AiFormationRole.SiegeTower) || HasRole(id, AiFormationRole.Catapult));

    internal bool Aggressive => Force.LeaderId is int ruler && Policy.AggressiveRulerIds.Contains(ruler);

    internal int MarchDays(SettlementState from, SettlementState to) =>
        Geography.Approaches(scenarioRules.MarchRanges!, from).GetValueOrDefault(to.Id, int.MaxValue);

    internal IEnumerable<SettlementState> Nearby(SettlementState source)
    {
        var geography = Geography;
        var days = geography.Approaches(scenarioRules.MarchRanges!, source);
        foreach (int id in days.Keys)
            if (GetSettlement(id) is { } place) yield return place;
        foreach (var border in geography.Neighbors(source.Id))
            if (!days.ContainsKey(border.Id) && GetSettlement(border.Id) is { IsDormant: false, IsDestroyed: false } site)
                yield return site;
    }

    internal bool CanStage(SettlementState source, SettlementState target, bool directed)
    {
        if (directed || Geography.Borders(source.Id, target.Id)) return true;
        int days = MarchDays(source, target);
        return days != int.MaxValue && (target.Kind == SettlementKind.City || days <= ResponseDays);
    }

    internal IEnumerable<SettlementState> Objectives(SettlementState source, int? directedId)
    {
        bool Eligible(SettlementState site) => Target(site) && site.Facility?.BuilderUnitId is null && rules.TryPlace(site, out _);
        if (directedId is int id && GetSettlement(id) is { } ordered && Eligible(ordered))
            yield return ordered;
        foreach (var site in Nearby(source))
            if (site.Id != directedId && Eligible(site) && CanStage(source, site, false)) yield return site;
    }

    internal OfficerState? DecisionMaker => (Corps.IsRoot ? Force.LeaderId : Corps.LeaderId) is int id
        ? engine.GetOfficer(id) : null;
    internal int Caution => Aggressive ? 0 : DecisionMaker?.Personality ?? 1;
}
