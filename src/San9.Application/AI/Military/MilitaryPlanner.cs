using System.Collections.Immutable;
using San9.Application.AI.Domestic;
using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Military;

/// <summary>One corps keeps its forecasts between work items. Only accepted commands change the snapshot.</summary>
internal sealed class MilitaryPlanner
{
    private readonly CorpsForces forces;
    private readonly MilitaryOrders orders;
    private readonly MilitaryNavigation navigation;
    private readonly GarrisonIntel garrisons;
    private readonly MarchRiskEvaluator risks;
    private readonly BattlefieldAssessment battlefield;
    private readonly SiegeAssessment sieges;
    private readonly TacticSelection selection;
    private readonly FormationPlanner formations;
    private readonly DefenseAssignments defenses;
    private readonly AiRandom random;
    private WorldSnapshot projected;

    internal MilitaryPlanner(SimulationEngine engine, ScenarioInitialState content, MilitaryRulebook rules,
        ScenarioRules scenarioRules, TurnPlanningContext planning, int corpsId, CommandContext context, AiRandom random,
        Func<GameCommand, PreparedDeployment?, bool> submit, DomesticProjection? projection = null)
    {
        this.random = random;
        projected = engine.Snapshot;
        forces = new(engine, content, rules, scenarioRules, planning, corpsId, projection);
        orders = new(forces, engine, context, submit, Refresh);
        navigation = new(forces, planning, scenarioRules);
        garrisons = new(forces);
        risks = new(forces, navigation, garrisons);
        battlefield = new(forces, navigation, garrisons);
        sieges = new(forces, navigation, battlefield, garrisons);
        selection = new(forces, random);
        formations = new(forces, orders, navigation, battlefield, selection, random);
        defenses = new(forces, navigation, risks, battlefield, sieges, formations);
    }

    internal ImmutableArray<Campaign> Campaigns => orders.Campaigns;
    internal ImmutableHashSet<int> AbandonedTargets { get => orders.AbandonedTargets; init => orders.AbandonedTargets = value; }
    internal IReadOnlyList<DefensePriority> Defenses => defenses.Priorities;
    internal IReadOnlySet<int>? EmptiedFacilities => orders.EmptiedFacilities;

    internal BattlefieldAssessment StaffingIntel()
    {
        Refresh();
        return battlefield;
    }

    // Other work can change the world between runs. Within a run, only Send can advance it.
    private void Refresh()
    {
        var world = forces.World;
        if (ReferenceEquals(projected, world)) return;
        var changes = new MilitaryChanges(projected, world, forces.CorpsId);
        forces.Invalidate(changes);
        navigation.Invalidate(changes);
        garrisons.Invalidate(changes);
        risks.Invalidate();
        battlefield.Invalidate(changes);
        sieges.Invalidate();
        selection.Invalidate(changes);
        formations.Invalidate();
        defenses.Invalidate(changes);
        projected = world;
    }

    internal static bool Handles(AiWork work) => work is AiWork.Attack or AiWork.FulfillRequest or
        AiWork.Deploy or AiWork.Retreat or AiWork.Transport;

    internal AiWorkReport Run(AiWork work, int maximumAttempts, AiState state, AiCorpsState strategy, bool continuationOnly = false)
    {
        using var diagnostics = new PathSearchDiagnostics();
        Refresh();
        navigation.BeginWork();
        orders.Begin(maximumAttempts, state);
        switch (work)
        {
            case AiWork.Attack:
            case AiWork.FulfillRequest:
                PlanOffense(work, state, strategy, continuationOnly);
                break;
            case AiWork.Retreat:
                var estimates = CreateAssaultEstimate();
                var group = state.Forces.FirstOrDefault(f => f.ForceId == forces.Owner)?.Group ?? AiGroup.Unassigned;
                var routes = new CampaignRouteReview(forces, orders, navigation, risks, estimates, CreateMarchApproach(), group);
                new WithdrawalPlanner(forces, orders, navigation, battlefield, sieges, defenses, estimates, routes).Retreat();
                break;
            case AiWork.Deploy:
                var evacuation = new EvacuationPlanner(forces, orders, navigation, risks, battlefield, sieges, formations, defenses);
                new DefensePlanner(forces, orders, navigation, risks, battlefield, sieges, formations,
                    defenses, evacuation).Deploy();
                defenses.ReviewDefense();
                break;
            case AiWork.Transport:
                CreateTransportPlanner().Transport();
                break;
        }
        return orders.Report(work, navigation, diagnostics);
    }

    private TransportPlanner CreateTransportPlanner() =>
        new(forces, orders, navigation, risks, battlefield, sieges, garrisons, formations, defenses);

    private AssaultEstimate CreateAssaultEstimate() => new(forces, orders, navigation, battlefield, garrisons, sieges, selection);
    private MarchApproach CreateMarchApproach() => new(forces, navigation, risks, battlefield, formations);

    private void PlanOffense(AiWork work, AiState state, AiCorpsState strategy, bool continuationOnly)
    {
        var estimates = CreateAssaultEstimate();
        var approaches = CreateMarchApproach();
        var sources = new AttackSources(forces, orders, battlefield, formations, defenses);
        if (work == AiWork.FulfillRequest)
        {
            new AttackRequestPlanner(forces, orders, sources, approaches, risks, estimates, formations)
                .FulfillRequest();
            return;
        }
        var construction = new ConstructionPlanner(forces, orders, navigation, risks, selection);
        var waves = new WavePlanner(forces, orders, navigation, risks, battlefield, estimates, selection,
            formations, approaches);
        var assaults = new AssaultPlanner(forces, estimates, approaches, construction);
        var scheduler = new CampaignScheduler(forces, orders, navigation, risks, estimates, formations, approaches, waves);
        var fronts = new FrontPlanner(forces, orders, battlefield, defenses);
        var muster = new MusterPlanner(forces, orders, navigation, risks, battlefield, garrisons, estimates,
            formations, approaches, CreateTransportPlanner());
        var forward = new ForwardPlanner(forces, orders, navigation, risks, battlefield, estimates, selection, formations, approaches);
        new CampaignPlanner(forces, orders, navigation, estimates, approaches, fronts, muster, forward, sources, assaults, scheduler, random)
            .Attack(state, strategy, continuationOnly);
    }
}
