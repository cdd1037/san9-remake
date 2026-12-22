using System.Security.Cryptography;
using San9.Application.AI.Military;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Diagnostics;

// Scoped to the first operation of a private comparison session. Never part of AI state.
internal sealed class AttackTrial(int forceId, int targetId, bool defer)
{
    internal int ForceId => forceId;
    internal bool Defer => defer;
    internal AttackDecision? Decision { get; private set; }
    internal int Accepted { get; set; }

    internal void Verify(AttackDecision? expected)
    {
        if (Decision is null)
            throw new InvalidOperationException("No matching regular attack was selected in the first xun.");
        if (!Defer && Accepted != Decision.Prepared.Length)
            throw new InvalidOperationException("The original attack batch was not fully accepted.");
        if (Defer && CanonicalJson.Text(Decision) != CanonicalJson.Text(expected))
            throw new InvalidOperationException("The branches selected different attack batches.");
    }

    internal AttackTrial? Select(CorpsForces forces, int objective, int target, IReadOnlyList<PreparedDeployment> ready)
    {
        if (Decision is not null || target != targetId || !ready.Any(p =>
            p.Command.Order.Kind == MilitaryOrderKind.AttackSettlement && p.Command.Order.SettlementId == target)) return null;
        Decision = new(forces.CorpsId, objective, forces.World.Revision, forces.World.Simulation.NextSequence,
            [.. ready.Select(p => p.Command)]);
        return this;
    }
}

public sealed record AttackDecision(int CorpsId, int ObjectiveId, long Revision, long NextSequence, DeployUnitCommand[] Prepared);
public sealed record AttackTotals(long DeployedToTarget, long BattleSoldierLoss, long BattleDead, long Food, long Money, int Cities)
{
    internal AttackTotals Minus(AttackTotals other) => new(DeployedToTarget - other.DeployedToTarget,
        BattleSoldierLoss - other.BattleSoldierLoss, BattleDead - other.BattleDead,
        Food - other.Food, Money - other.Money, Cities - other.Cities);
}

public sealed record AttackOutcome(GameClock End, long Days, bool Terminal, GameClock? FirstDeployment,
    GameClock? FirstStrike, GameClock? FirstCapture, int? TargetOwnerId, uint? TargetSoldiers,
    int[] HeldCityIds, AttackTotals Totals, string FinalSaveSha256,
    AttackCheckpoint[] Checkpoints, TerminalResult? TerminalResult);

public sealed record AttackComparison(string ScenarioId, int ForceId, int TargetId, GameClock Start, int RequestedXuns,
    AttackDecision Decision, AttackCheckpoint Initial, AttackOutcome Baseline, AttackOutcome Deferred)
{
    public AttackTotals DeferredMinusBaseline => Deferred.Totals.Minus(Baseline.Totals);

    public static AttackComparison Run(ScenarioInitialState content, SessionSnapshot start, int forceId, int targetId, int xuns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(xuns);
        var world = start.World;
        if (world.Simulation is not { Boundary: SimulationBoundary.Stable, ActiveControl: 0 } ||
            !world.Clock.IsXunBoundary || world.Simulation.Controls.Any(c => c.Kind != ControllerKind.Automatic))
            throw new InvalidOperationException("Attack comparison requires an automatic session at the start of a xun.");

        var original = new AttackTrial(forceId, targetId, defer: false);
        var deferred = new AttackTrial(forceId, targetId, defer: true);
        var baselineSession = GameSession.Restore(content, start);
        var observations = CreateObservations(baselineSession);
        var initial = observations.Read(baselineSession.Snapshot, world.Clock);
        var baseline = Simulate(original, baselineSession, observations);
        var deferredSession = GameSession.Restore(content, start);
        var alternative = Simulate(deferred, deferredSession, CreateObservations(deferredSession));
        return new(start.ScenarioId, forceId, targetId, world.Clock, xuns, original.Decision!, initial, baseline, alternative);

        AttackObservations CreateObservations(GameSession session) =>
            new(forceId, targetId, session.MilitaryRules, content.AiPolicy.Military.FortifiedFacilityIds);

        AttackOutcome Simulate(AttackTrial trial, GameSession session, AttackObservations observations)
        {
            List<AttackCheckpoint> checkpoints = [];
            for (int i = 0; i < xuns && session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; i++)
            {
                var trace = new AttackDiagnostics(forceId);
                var today = session.Snapshot.Clock;
                Play(new PrepareAdvanceOperation(), trace, i == 0 ? trial : null);
                if (i == 0) trial.Verify(original.Decision);
                observations.ObserveOrders(today, trace);
                for (int day = 0; day < 10 && session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; day++)
                    Play(new AdvanceDayOperation());
                if (i + 1 is 3 or 9 or 18 or 36 || i + 1 == xuns || session.Snapshot.Simulation.Boundary == SimulationBoundary.Terminal)
                    checkpoints.Add(observations.Read(session.Snapshot, world.Clock));
            }
            var end = session.Snapshot;
            var last = checkpoints[^1];
            var force = last.Forces.Single(f => f.ForceId == forceId);
            bool terminal = end.Simulation.Boundary == SimulationBoundary.Terminal;
            var totals = new AttackTotals(last.DeployedToTarget, force.BattleSoldierLoss, force.BattleDead,
                force.Food.Stock, force.Money.Stock, force.CityIds.Length);
            return new(end.Clock, last.Days, terminal, observations.FirstDeployment, observations.FirstStrike,
                observations.FirstCapture, last.TargetOwnerId, last.TargetSoldiers, force.CityIds, totals,
                Convert.ToHexString(SHA256.HashData(SaveService.Encode(session))), [.. checkpoints], terminal ? session.GetTerminalResult() : null);

            void Play(SessionOperation operation, AttackDiagnostics? trace = null, AttackTrial? choice = null)
            {
                var result = session.Apply(session.Request(operation), trace, choice);
                if (result.Disposition != SessionDisposition.Accepted || result.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                    throw new InvalidOperationException($"Attack comparison stopped at {session.Snapshot.Clock}: {result.Rejection}.");
                observations.Observe(result);
            }
        }
    }
}
