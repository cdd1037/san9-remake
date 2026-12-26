using System.Collections.Immutable;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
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
    private sealed class Budget(AiWork work, int limit)
    {
        internal AiWork Work => work;
        internal int Limit => limit;
        internal int Remaining => limit - Attempts;
        internal int Attempts, Submitted, Rejected, Empty;

        internal AiWorkReport Report(int corpsId, bool incomplete = false) =>
            new(corpsId, work, incomplete ? AiWorkEnd.AnalysisIncomplete :
                Remaining == 0 ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.NoCandidates, Attempts, Submitted)
                { Rejected = Rejected, EmptyPlans = Empty };
    }

    private Budget primary = null!;
    private Budget? fulfillment;
    internal int Limit => primary.Limit;
    internal int Remaining => primary.Remaining;
    internal int Submitted => primary.Submitted;
    internal bool AttackAllowed => primary.Work == AiWork.Attack;
    internal bool CanFulfill => fulfillment is { Remaining: > 0 } && Stable;
    internal AiWorkReport? PairedReport => AttackAllowed ? fulfillment?.Report(forces.CorpsId) : null;
    internal RequestAllocation? RequestAllocation { get; set; }
    internal HashSet<int>? EmptiedFacilities { get; private set; }
    internal CampaignCommitments Commitments { get; private set; }
    internal ImmutableArray<Campaign> Campaigns
    {
        get;
        set
        {
            field = value;
            Commitments = new(value, forces.CorpsId);
        }
    } = [];
    internal ImmutableHashSet<int> AbandonedTargets { get; set; } = [];

    internal bool IsAssemblyBase(int homeId) => Campaigns.Any(c => c.BaseId == homeId && c.Preparing);

    internal void Begin(AiWork work, int maximumAttempts, ImmutableArray<Campaign> campaigns, int requestAttempts = 0)
    {
        primary = new(work, maximumAttempts);
        fulfillment = work == AiWork.FulfillRequest ? primary :
            requestAttempts > 0 ? new(AiWork.FulfillRequest, requestAttempts) : null;
        EmptiedFacilities = null;
        Campaigns = campaigns.IsEmpty ? [] : campaigns
            .Where(c => c.CorpsId == forces.CorpsId && c.ForceId == forces.Owner).ToImmutableArray();
    }

    internal AiWorkReport Report(MilitaryNavigation navigation, PathSearchDiagnostics diagnostics) =>
        primary.Report(forces.CorpsId, navigation.Incomplete) with
        {
            PathQueries = navigation.PathQueries, PathSearches = diagnostics.Queries, PathExpanded = diagnostics.Expanded,
            PathEndpointExpanded = diagnostics.EndpointExpanded
        };

    private bool Stable => forces.World.Simulation.Boundary == SimulationBoundary.Stable;
    internal bool More => Remaining > 0 && Stable;

    internal T Command<T>(Func<Guid, int, long, T> create) where T : GameCommand
    {
        long sequence = forces.World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, forces.Owner), forces.Owner, sequence);
    }

    internal bool Redirect(int unitId, MilitaryOrder order, UnitPolicies policies, bool marchRetreat = false) =>
        Send(Command((id, owner, sequence) => new OrderUnitCommand(id, owner, sequence, unitId, order)
            { Policies = policies, MarchRetreat = marchRetreat }));

    // Preparation uses one snapshot. Only the envelope changes as the batch is committed.
    // A refusal leaves the accepted prefix in the world and cancels its dependants.
    internal IReadOnlyList<UnitState> SendBatch(IReadOnlyList<PreparedDeployment> ready, bool fromPending = false)
    {
        if (ready.Count == 0 || ready.Count > Remaining) return [];
        var accepted = new List<UnitState>(ready.Count);
        foreach (var deployment in ready)
        {
            if (!More) break;
            long sequence = forces.World.Simulation.NextSequence;
            long unitId = forces.World.Simulation.NextUnitId;
            var command = deployment.Command with { CommandId = SimulationIdentity.Command(sequence, forces.Owner), Sequence = sequence };
            if (!Send(command, deployment, fromPending)) break;
            accepted.Add(forces.GetUnit(checked((int)unitId))!);
        }
        return accepted;
    }

    internal bool Send(GameCommand? command, PreparedDeployment? preparation = null, bool fromPending = false) =>
        Send(primary, command, preparation, fromPending, out _);

    internal bool SendRequest(DeployUnitCommand? command, out bool prepared)
    {
        prepared = false;
        return CanFulfill && Send(fulfillment!, command, null, false, out prepared);
    }

    private bool Send(Budget budget, GameCommand? command, PreparedDeployment? preparation, bool fromPending,
        out bool prepared)
    {
        budget.Attempts++;
        if (command is DeployUnitCommand deploy && preparation is null &&
            PrepareDeployments().TryPrepare(deploy, out preparation) != CommandRejection.None)
            command = null;
        prepared = command is not null;
        if (command is null) { budget.Empty++; return false; }
        bool accepted = submit(command, preparation);
        if (command is DeployUnitCommand { Order.Kind: MilitaryOrderKind.AttackSettlement } attack)
            forces.Diagnostics?.Submitted(forces.CorpsId, budget.Work, attack, accepted, fromPending);
        if (!accepted) { budget.Rejected++; return false; }
        budget.Submitted++;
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
