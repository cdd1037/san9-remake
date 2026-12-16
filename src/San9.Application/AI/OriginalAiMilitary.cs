using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>One corps shares snapshot-bound forecasts across military work. Only public commands change the world.</summary>
internal sealed partial class OriginalAiMilitary(SimulationEngine engine, ScenarioInitialState content,
    MilitaryRulebook rules, ScenarioRules scenarioRules,
    OriginalAiPlanningContext planning,
    int corpsId, CommandContext context, OriginalAiRandom random, Func<GameCommand, PreparedDeployment?, bool> submit,
    OriginalAiProjection? projection = null)
{
    private WorldSnapshot World => engine.Snapshot;
    private OriginalAiProjection Economy => projection ??= new(engine, content, corpsId, Geography, content.OriginalAi.RecruitmentEnabled);
    private long OffensiveFunds => Force.IsBarbarian ? Corps.Treasury.Money : Economy.Budget().Spendable;
    private bool Advanced => World.Simulation.NewGame.Difficulty == GameDifficulty.Advanced;
    private CorpsState Corps { get { Refresh(); return currentCorps ??= World.Corps.Single(c => c.Id == corpsId); } }
    private int Owner => Corps.OwnerId;
    private ForceState Force { get { Refresh(); return currentForce ??= World.Forces.Single(f => f.Id == Owner); } }
    private OriginalAiMilitaryDefinition Policy => content.OriginalAi.Military;
    private GovernanceRulebook Governance => scenarioRules.Governance;
    private TreasureRulebook Treasures => scenarioRules.Treasures;
    private MilitaryCityNetwork CityNeighbors => scenarioRules.MilitaryCities;
    private WorldSnapshot? projected;
    private ImmutableDictionary<int, OfficerAbilities>? abilities;
    private CorpsState? currentCorps;
    private ForceState? currentForce;
    private SettlementState[]? places;
    private SettlementState[]? workSources;
    private Dictionary<int, OfficerState[]>? people;
    private HashSet<int>? travelers;
    private HashSet<int> Travelers => travelers ??= OriginalAiStaffing.Traveling(World);
    private readonly Dictionary<int, OfficerState[]> commandersByPlace = [];
    private readonly Dictionary<int, long> reserves = [];
    private readonly Dictionary<int, (int Land, int? Naval)?> attackFormations = [];
    private readonly Dictionary<int, ImmutableDictionary<int, TacticSource>> skills = [];
    private Dictionary<int, long>? assignedTroops;
    private MilitaryRouteQueryContext? navigation;
    private MilitaryOrderQuery? orderQuery;
    private Dictionary<int, UnitState[]>? pressure;
    private Dictionary<int, UnitState[]>? pressureWithNew;
    private readonly Dictionary<int, List<UnitState>> mainAttacks = [];
    private readonly HashSet<int> attackDestinations = [];
    private readonly Dictionary<int, int?> waypointArrivals = [];
    private readonly Dictionary<int, bool> opponents = [];
    private OriginalAiGeography Geography => planning.Get(World);
    private MilitaryOrderQuery OrderQuery { get { Refresh(); return orderQuery ??= new(World, rules); } }
    private MilitaryRouteQueryContext Navigation { get { Refresh(); return navigation ??= new(World, rules); } }
    private ImmutableDictionary<int, OfficerAbilities> Abilities { get { Refresh(); return abilities ??= engine.GetAbilities(World); } }
    private readonly Dictionary<(UnitState Unit, MilitaryOrder Order, int? MovingUnit), Route?> routes = [];
    private readonly Dictionary<(int Source, UnitTravel Travel, UnitPolicies Policies), UnitState?> departures = [];
    private readonly Dictionary<int, MilitaryOrder?> orders = [];
    private void Refresh()
    {
        if (ReferenceEquals(projected, World)) return;
        var world = World;
        // Failed candidates share the same inputs. Never retain command eligibility across revisions.
        batteries?.Clear();
        workSources = null;
        commandersByPlace.Clear();
        reserves.Clear();
        forecasts?.Clear();
        attackFormations.Clear();
        bool placesChanged = projected is null || projected.Settlements != world.Settlements;
        bool corpsChanged = projected is null || projected.Corps != world.Corps;
        bool ownerChanged = projected is null || corpsChanged &&
            projected.Corps.Single(c => c.Id == corpsId).OwnerId != world.Corps.Single(c => c.Id == corpsId).OwnerId;
        bool officersChanged = projected is null || projected.Officers != world.Officers;
        bool unitsChanged = projected is null || projected.Units != world.Units;
        bool diplomacyChanged = projected is null || projected.Forces != world.Forces || projected.Relations != world.Relations ||
            projected.Simulation.Alliance != world.Simulation.Alliance || projected.Simulation.AttackRequests != world.Simulation.AttackRequests;
        bool tasksChanged = projected is null || projected.Simulation.Tasks != world.Simulation.Tasks;
        if (tasksChanged) travelers = null;
        if (placesChanged || unitsChanged || diplomacyChanged || officersChanged || corpsChanged || tasksChanged)
        {
            overview = null;
            defenseReviewed = false;
        }
        if (officersChanged || placesChanged || projected!.Treasures != world.Treasures || projected.Forces != world.Forces)
            observed = null;
        if (officersChanged || projected!.Treasures != world.Treasures) abilities = null;
        if (officersChanged || ownerChanged || projected!.Treasures != world.Treasures || projected.Forces != world.Forces)
            skills.Clear();
        if (diplomacyChanged || ownerChanged) opponents.Clear();
        if (corpsChanged) currentCorps = null;
        if (diplomacyChanged || corpsChanged) currentForce = null;
        if (placesChanged || corpsChanged) places = null;
        if (officersChanged || corpsChanged || tasksChanged) people = null;
        if (officersChanged || ownerChanged || projected!.Treasures != world.Treasures || tasksChanged) garrisonLeaders = null;
        if (placesChanged || unitsChanged || corpsChanged || diplomacyChanged) assignedTroops = null;
        // Strategic routes read targets, occupancy and diplomacy, not treasury or acted flags.
        if (placesChanged || unitsChanged || diplomacyChanged || ownerChanged)
        {
            navigation = null;
            orderQuery = null;
            pressure = pressureWithNew = null;
            mainAttacks.Clear();
            attackDestinations.Clear();
            waypointArrivals.Clear();
            routes.Clear();
            departures.Clear();
            orders.Clear();
        }
        projected = world;
    }
    internal ImmutableArray<OriginalAiCampaign> Campaigns { get; private set; } = [];
    private int attempts, submitted, rejected, empty, paths;
    private bool incomplete;
    private int limit;
    private bool More => attempts < limit && World.Simulation.Boundary == SimulationBoundary.Stable;
    private bool Direct(SettlementState s) => s.OwnerId == Owner && Corps.Includes(s.CorpsId);
    private bool Direct(UnitState u) => u.OwnerId == Owner && Corps.Includes(u.CorpsId);
    private static bool FieldUnit(UnitState u) => !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null;
    internal static bool Active(UnitState u) => FieldUnit(u) &&
        u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised or UnitCondition.NoFormation);
    private static bool Departed(UnitState u) => Active(u) && u.HasEnteredDailyCycle;
    private bool DeploymentCandidate(UnitState u) => Active(u) && (Advanced || u.HasEnteredDailyCycle);
    private SettlementState[] Places
    {
        get
        {
            Refresh();
            return places ??= World.Settlements.Where(s => Direct(s) && CanReceive(s)).ToArray();
        }
    }
    // Ordinary automatic work uses queried normal status; defensive deployment has its own raw-state gate.
    private SettlementState[] WorkSources
    {
        get { Refresh(); return workSources ??= Places.Where(s => engine.CanStartSettlementWork(s.Id)).ToArray(); }
    }

    private OfficerState[] People(int home)
    {
        Refresh();
        if (people is null)
        {
            var busy = World.Simulation.Tasks.Where(t => t.ForceId == Owner).Select(t => t.OfficerId).ToHashSet();
            people = World.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == Owner &&
                p.SettlementId is not null && p.UnitId is null && !p.Acted && !busy.Contains(p.Id))
                .GroupBy(p => p.SettlementId!.Value).ToDictionary(g => g.Key, g => g.ToArray());
        }
        return people.GetValueOrDefault(home, []);
    }
    private long Assigned(int target)
    {
        Refresh();
        assignedTroops ??= [];
        if (!assignedTroops.TryGetValue(target, out long soldiers))
        {
            foreach (var unit in World.Units)
                if (unit.OwnerId == Owner && Active(unit) && unit.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit } order &&
                    order.UnitId == target && (CoversApproach(unit, target) || ArrivesWithin(unit, order, ResponseDays)))
                    soldiers += unit.Soldiers;
            assignedTroops[target] = soldiers;
        }
        return soldiers;
    }
    private OfficerAbilities Ability(OfficerState p) => Abilities[p.Id];
    private OfficerState[] Commanders(IEnumerable<OfficerState> people) => Governance.OrderCommanders(people, Abilities).ToArray();
    private OfficerState[] CommandersAt(int home)
    {
        Refresh();
        if (!commandersByPlace.TryGetValue(home, out var ordered))
            commandersByPlace[home] = ordered = Commanders(People(home));
        return ordered;
    }
    private (int Land, int? Naval)? AttackFormation(int home)
    {
        Refresh();
        if (!attackFormations.TryGetValue(home, out var pair))
            attackFormations[home] = pair = CommandersAt(home).FirstOrDefault() is { } commander ? Basic([commander]) : null;
        return pair;
    }
    private uint Capacity(OfficerState p) => CommanderCapacity.Read(Force, p, Governance);
    private int City(int place) => content.RegionCityIds.GetValueOrDefault(place, place);
    private bool Near(int first, int second) => City(first) == City(second) || CityNeighbors.AreNeighbors(City(first), City(second));
    private bool Local(int from, int to) => Near(from, to) || Geography.Borders(from, to);
    private bool StrategicOpponent(int id)
    {
        Refresh();
        if (!opponents.TryGetValue(id, out bool result))
            opponents[id] = result = OriginalAiStrategy.IsOpponent(World, Owner, id);
        return result;
    }
    private bool Opponent(int? owner) => owner is int id && id != Owner &&
        (StrategicOpponent(id) || World.Forces.Any(f => f.Id == id && f.IsBarbarian && !f.IsEliminated && !f.IsDormant));
    private bool Target(SettlementState s) => !s.IsDormant && !s.IsDestroyed && s.OwnerId != Owner &&
        (s.OwnerId is null || StrategicOpponent(s.OwnerId.Value));
    private bool Fortified(SettlementState s) => s.Kind == SettlementKind.City ||
        rules.TryPlace(s, out var p) && p.FacilityTypeId is int type && Policy.FortifiedFacilityIds.Contains(type);
    private long BuildingReserve(SettlementState s)
    {
        Refresh();
        if (!Geography.Frontier(s.Id, Owner)) return 0;
        long amount = s.Kind == SettlementKind.City ? Policy.FrontierCityReserve : rules.TryPlace(s, out var place) &&
            place.FacilityTypeId is int type ? Policy.FrontierFacilityReserves.GetValueOrDefault(type) : 0;
        return (Math.Min(150000, amount) + 2499) / 2500 * 2500;
    }
    private long Reserve(SettlementState s)
    {
        Refresh();
        if (!reserves.TryGetValue(s.Id, out long reserve))
            reserves[s.Id] = reserve = Math.Max(Fortified(s) ? 10000L : 0, Pressure(s.Id).Sum(u => (long)u.Soldiers) * 2 / 3);
        return reserve;
    }
    private GameCommand Command(Func<Guid, int, long, GameCommand> create)
    {
        long sequence = World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, Owner), Owner, sequence);
    }
    private bool Send(GameCommand? command, PreparedDeployment? preparation = null)
    {
        attempts++;
        if (command is DeployUnitCommand deploy && preparation is null &&
            engine.PrepareDeployments(context).TryPrepare(deploy, out preparation) != CommandRejection.None)
            command = null;
        if (command is null) { empty++; return false; }
        if (!submit(command, preparation)) { rejected++; return false; }
        submitted++;
        return true;
    }
    private bool Legal(GameCommand command) => engine.GetPreparationEligibility(context, command) == CommandRejection.None;
    internal static bool Handles(OriginalAiWork work) => work is OriginalAiWork.Attack or OriginalAiWork.FulfillRequest or
        OriginalAiWork.Deploy or OriginalAiWork.Retreat or OriginalAiWork.Transport;

    internal OriginalAiWorkReport Run(OriginalAiWork work, int maximumAttempts, OriginalAiState state, OriginalAiCorpsState strategy)
    {
        using var diagnostics = new PathSearchDiagnostics();
        attempts = submitted = rejected = empty = paths = 0; incomplete = false; limit = maximumAttempts;
        Campaigns = state.Campaigns.IsEmpty ? [] : state.Campaigns.Where(c => c.CorpsId == corpsId && c.ForceId == Owner).ToImmutableArray();
        switch (work)
        {
            case OriginalAiWork.Attack: Attack(state, strategy); break;
            case OriginalAiWork.FulfillRequest: FulfillRequest(); break;
            case OriginalAiWork.Retreat: Retreat(); break;
            case OriginalAiWork.Deploy: Deploy(); ReviewDefense(); break;
            case OriginalAiWork.Transport: Transport(); break;
        }
        return new(corpsId, work, incomplete ? OriginalAiWorkEnd.AnalysisIncomplete : attempts >= limit ?
            OriginalAiWorkEnd.AttemptsExhausted : OriginalAiWorkEnd.NoCandidates, attempts, submitted)
            { Rejected = rejected, EmptyPlans = empty, PathQueries = paths, PathSearches = diagnostics.Queries,
                PathExpanded = diagnostics.Expanded, PathEndpointExpanded = diagnostics.EndpointExpanded };
    }

    private (int Land, int? Naval)? Basic(OfficerState[] people, bool march = false, long? money = null)
    {
        long budget = money ?? Corps.Treasury.Money;
        var land = AvailableFormations(people, false, budget);
        var choice = march && Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int preferred)
            ? land.FirstOrDefault(f => f.Id == preferred) : null;
        choice ??= land.FirstOrDefault();
        if (choice is null) return null;
        var naval = AvailableFormations(people, true, budget - choice.DeploymentCost)
            .FirstOrDefault(f => f.Id == rules.BasicNavalFormationId && rules.ValidFormationPair(choice.Id, f.Id));
        return (choice.Id, naval?.Id);
    }
    private FormationRule[] AvailableFormations(OfficerState[] people, bool naval, long money) => rules.Formations.Values
        .Where(f => f.TravelMode == (naval ? TravelMode.Water : TravelMode.Land) && f.Id != rules.UnformedFormationId &&
            rules.CanSelectFormation(Force, f.Id) && f.DeploymentCost <= money && f.OfficerCapacity >= people.Length &&
            (f.RequiredTacticId is not int required || HasTactic(people, required)))
        .OrderBy(f => f.Id).ToArray();
    private UnitPolicies Policies(bool fallback = false) => fallback ? new(false, false, false, true) :
        Force.IsBarbarian ? new(true, true, true, false) : new(false, false, true, true);
    internal static uint MinimumAttack(SettlementState source) => source.Kind == SettlementKind.City ? 10000u : 5000u;
}
