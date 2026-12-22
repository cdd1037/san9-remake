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
    int[] HeldCityIds, AttackTotals Totals, string FinalSaveSha256);

public sealed record AttackComparison(string ScenarioId, int ForceId, int TargetId, GameClock Start, int RequestedXuns,
    AttackDecision Decision, AttackOutcome Baseline, AttackOutcome Deferred)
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
        var baseline = Simulate(original);
        var alternative = Simulate(deferred);
        return new(start.ScenarioId, forceId, targetId, world.Clock, xuns, original.Decision!, baseline, alternative);

        AttackOutcome Simulate(AttackTrial trial)
        {
            var session = GameSession.Restore(content, start);
            GameClock? deployment = null, strike = null, capture = null;
            long deployed = 0, losses = 0, dead = 0;
            for (int i = 0; i < xuns && session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; i++)
            {
                var trace = new AttackDiagnostics(forceId);
                var today = session.Snapshot.Clock;
                Play(new PrepareAdvanceOperation(), trace, i == 0 ? trial : null);
                if (i == 0) trial.Verify(original.Decision);
                foreach (var order in trace.Submissions)
                {
                    if (!order.Accepted || order.Command.Order.SettlementId != targetId) continue;
                    deployment ??= today;
                    deployed += order.Command.Soldiers;
                }
                for (int day = 0; day < 10 && session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; day++)
                    Play(new AdvanceDayOperation());
            }
            var end = session.Snapshot;
            var held = end.Settlements.Where(s => s.OwnerId == forceId && s.Kind == SettlementKind.City && !s.IsDormant && !s.IsDestroyed)
                .Select(s => s.Id).Order().ToArray();
            var target = end.Settlements.FirstOrDefault(s => s.Id == targetId);
            var corps = end.Corps.Where(c => c.OwnerId == forceId).ToArray();
            return new(end.Clock, end.Clock.DayNumber - world.Clock.DayNumber,
                end.Simulation.Boundary == SimulationBoundary.Terminal, deployment, strike, capture, target?.OwnerId, target?.Soldiers,
                held, new(deployed, losses, dead, corps.Sum(c => (long)c.Treasury.Food), corps.Sum(c => (long)c.Treasury.Money), held.Length),
                Convert.ToHexString(SHA256.HashData(SaveService.Encode(session))));

            void Play(SessionOperation operation, AttackDiagnostics? trace = null, AttackTrial? choice = null)
            {
                var result = session.Apply(session.Request(operation), trace, choice);
                if (result.Disposition != SessionDisposition.Accepted || result.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                    throw new InvalidOperationException($"Attack comparison stopped at {session.Snapshot.Clock}: {result.Rejection}.");
                foreach (var e in result.Events)
                {
                    if (e is BattleDamageEvent hit)
                    {
                        if (hit.Source?.ForceId == forceId && hit.SettlementId == targetId) strike ??= hit.Clock;
                        if (hit.Target?.ForceId != forceId) continue;
                        losses += hit.SoldierLoss;
                        dead += hit.Dead;
                    }
                    else if (e is SettlementCapturedEvent taken && taken.SettlementId == targetId &&
                        taken.Result.OwnerId == forceId && !taken.Destroyed) capture ??= taken.Clock;
                }
            }
        }
    }
}
