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
    private readonly AssaultEstimate estimates;
    private readonly TacticSelection selection;
    private readonly FormationPlanner formations;
    private readonly DefenseAssignments defenses;
    private readonly AttackSources sources;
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
        estimates = new(forces, navigation, battlefield, garrisons, sieges);
        selection = new(forces, garrisons);
        formations = new(forces, orders, navigation, battlefield, selection, sieges);
        defenses = new(forces, navigation, risks, battlefield, sieges, formations);
        sources = new(forces, orders, battlefield, formations, defenses);
    }

    internal ImmutableArray<Campaign> Campaigns => orders.Campaigns;
    internal AiWorkReport? PairedReport => orders.PairedReport;
    internal RequestAllocation? RequestAllocation { get => orders.RequestAllocation; init => orders.RequestAllocation = value; }
    internal ImmutableHashSet<int> AbandonedTargets { get => orders.AbandonedTargets; init => orders.AbandonedTargets = value; }
    internal IReadOnlyList<DefensePriority> Defenses => defenses.Priorities;
    internal IReadOnlySet<int>? EmptiedFacilities => orders.EmptiedFacilities;

    internal BattlefieldAssessment StaffingIntel()
    {
        Refresh();
        return battlefield;
    }

    internal IReadOnlySet<int> TradeReserve(AiState state, AiCorpsState strategy, WorkWindow attack, bool fulfill)
    {
        Refresh();
        return sources.TradeReserve(state, strategy, attack, fulfill);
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
        defenses.Invalidate(changes);
        projected = world;
    }

    internal static bool Handles(AiWork work) => work is AiWork.Attack or AiWork.FulfillRequest or
        AiWork.Deploy or AiWork.Retreat or AiWork.Transport;

    internal AiWorkReport Run(AiWork work, int maximumAttempts, AiState state, AiCorpsState strategy,
        bool continuationOnly = false, int requestAttempts = 0)
    {
        using var diagnostics = new PathSearchDiagnostics();
        Refresh();
        navigation.BeginWork();
        orders.Begin(work, maximumAttempts, state.Campaigns, requestAttempts);
        switch (work)
        {
            case AiWork.Attack:
            case AiWork.FulfillRequest:
                if (work == AiWork.Attack || forces.AttackRequest is not null)
                    PlanOffense(new(forces, battlefield, strategy), continuationOnly);
                break;
            case AiWork.Retreat:
                var priorities = new OffensiveStrategy(forces, battlefield, strategy);
                var routes = new CampaignRouteReview(forces, orders, navigation, risks, estimates, CreateMarchApproach(), priorities);
                new WithdrawalPlanner(forces, orders, navigation, battlefield, sieges, defenses, priorities, routes).Retreat();
                break;
            case AiWork.Deploy:
                var evacuation = new EvacuationPlanner(forces, orders, navigation, risks, battlefield, sieges, formations, defenses);
                new DefensePlanner(forces, orders, navigation, battlefield, sieges, formations,
                    defenses, evacuation).Deploy();
                defenses.ReviewDefense();
                break;
            case AiWork.Transport:
                CreateTransportPlanner().Transport();
                break;
        }
        return orders.Report(navigation, diagnostics);
    }

    private TransportPlanner CreateTransportPlanner() =>
        new(forces, orders, navigation, risks, battlefield, sieges, garrisons, formations, defenses);

    private MarchApproach CreateMarchApproach() => new(forces, navigation, risks, battlefield);

    private void PlanOffense(OffensiveStrategy strategy, bool continuationOnly)
    {
        var approaches = CreateMarchApproach();
        var assaults = new AssaultPlanner(forces, strategy, orders, battlefield, garrisons, estimates, approaches, formations);
        var requests = new AttackRequestPlanner(forces, sources, approaches, risks, estimates, formations, strategy, assaults);
        var waves = new WavePlanner(forces, navigation, risks, battlefield, formations, approaches);
        var scheduler = new CampaignScheduler(forces, orders, risks, estimates, formations, approaches,
            waves, strategy, assaults);
        var fronts = new FrontPlanner(forces, orders, battlefield, defenses);
        var muster = new MusterPlanner(forces, orders, navigation, risks, battlefield, garrisons, estimates,
            formations, approaches, CreateTransportPlanner(), strategy);
        var forward = new ForwardPlanner(forces, orders, navigation, risks, battlefield, estimates,
            formations, approaches, strategy, assaults);
        new CampaignPlanner(forces, orders, navigation, estimates, approaches, fronts, muster, forward,
            sources, assaults, scheduler, requests, random).Attack(strategy, continuationOnly);
    }
}
