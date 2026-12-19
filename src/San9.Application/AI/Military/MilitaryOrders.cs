using System.Collections.Immutable;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Military;

internal sealed class MilitaryOrders(CorpsForces forces, SimulationEngine engine, CommandContext context,
    Func<GameCommand, PreparedDeployment?, bool> submit, Action refresh)
{
    internal CommandContext Context => context;
    internal DeploymentPlan PrepareDeployments() => engine.PrepareDeployments(context);
    internal int Limit { get; private set; }
    internal int Remaining => Limit - attempts;
    internal int Submitted => submitted;
    internal HashSet<int>? EmptiedFacilities { get; private set; }
    internal HashSet<int>? ReservedOfficers { get; private set; }
    private int attempts, submitted, rejected, empty;
    internal ImmutableArray<Campaign> Campaigns { get; set; } = [];
    internal ImmutableHashSet<int> AbandonedTargets { get; set; } = [];

    internal void Begin(int maximumAttempts, AiState state)
    {
        attempts = submitted = rejected = empty = 0;
        EmptiedFacilities = null;
        Limit = maximumAttempts;
        ReservedOfficers = state.ReservedOfficers(forces.CorpsId);
        Campaigns = state.Campaigns.IsEmpty ? [] : state.Campaigns
            .Where(c => c.CorpsId == forces.CorpsId && c.ForceId == forces.Owner).ToImmutableArray();
    }

    internal AiWorkReport Report(AiWork work, MilitaryNavigation navigation, PathSearchDiagnostics diagnostics)
    {
        var end = navigation.Incomplete ? AiWorkEnd.AnalysisIncomplete :
            attempts >= Limit ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.NoCandidates;
        return new(forces.CorpsId, work, end, attempts, submitted)
        {
            Rejected = rejected, EmptyPlans = empty, PathQueries = navigation.PathQueries,
            PathSearches = diagnostics.Queries, PathExpanded = diagnostics.Expanded,
            PathEndpointExpanded = diagnostics.EndpointExpanded
        };
    }

    internal bool More => attempts < Limit && forces.World.Simulation.Boundary == SimulationBoundary.Stable;

    internal GameCommand Command(Func<Guid, int, long, GameCommand> create)
    {
        long sequence = forces.World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, forces.Owner), forces.Owner, sequence);
    }

    internal bool Redirect(int unitId, MilitaryOrder order, UnitPolicies policies) =>
        Send(Command((id, owner, sequence) => new OrderUnitCommand(id, owner, sequence, unitId, order) { Policies = policies }));

    internal bool Send(GameCommand? command, PreparedDeployment? preparation = null)
    {
        attempts++;
        if (command is DeployUnitCommand deploy && preparation is null &&
            PrepareDeployments().TryPrepare(deploy, out preparation) != CommandRejection.None)
            command = null;
        if (command is null) { empty++; return false; }
        if (!submit(command, preparation)) { rejected++; return false; }
        submitted++;
        refresh();
        var origin = command switch
        {
            DeployUnitCommand deployment => forces.GetSettlement(deployment.SettlementId),
            TransportUnitCommand transport => forces.GetSettlement(transport.SettlementId),
            _ => null
        };
        if (origin is { Kind: SettlementKind.Facility, Soldiers: 0 })
            (EmptiedFacilities ??= []).Add(origin.Id);
        return true;
    }

    internal bool Legal(GameCommand command) => engine.GetPreparationEligibility(context, command) == CommandRejection.None;
}
