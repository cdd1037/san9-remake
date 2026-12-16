using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed record Column(Sortie Sortie, long Credit, MarchRisk? Risk)
    {
        internal int Days => Sortie.Route.Days;
        internal DeployUnitCommand Command => Sortie.Command;
        internal int Arrival => Days + Command.DepartureDelayDays;
        internal int Wait(int end, bool reinforcing) => reinforcing || Sortie.Occupation ? 0 : Math.Clamp(end - Days, 0, 9);
    }

    // One risk calculation for comparing windows and checking the actually prepared orders.
    private long Delivered(List<Column> plans, AssaultPolicy policy, Sortie? screen = null)
    {
        long credit = 0;
        WaveExposure? exposure = null;
        foreach (var column in plans)
        {
            credit += column.Credit;
            if (column.Risk is null) continue;
            (exposure ??= new()).Add(column.Risk, column.Command.DepartureDelayDays, column.Credit);
        }
        if (exposure is null) return credit;
        return exposure.EffectiveCredit(credit, policy, Cover);

        long Cover(int site, long deadline) => ApproachingCover(site, deadline) +
            (screen?.Command.Order.SettlementId == site && screen.Route.Days <= deadline ? screen.Command.Soldiers : 0);
    }

    private long Cost(DeployUnitCommand command) => DeploymentCost((command.FormationId, command.NavalFormationId));

    // Each departure changes the garrison left for the next one. The public
    // rules round each post and each unit separately.
    private CampaignCost Include(CampaignCost cost, Sortie sortie, List<Column> prior)
    {
        var command = sortie.Command;
        var home = engine.GetSettlement(command.SettlementId)!;
        uint remaining = home.Soldiers;
        foreach (var column in prior)
            if (column.Command.SettlementId == home.Id) remaining -= column.Command.Soldiers;
        long daily = FoodSupplyForecast.DeploymentExpenditure(remaining, command.Soldiers, 1, home.Wounded, home.ConsumesFood);
        return cost.Together(new(Cost(command), daily, sortie.Route.Days + ReinforcementWindow));
    }

    // At most five different arrivals. Try the whole wave first. A shorter
    // approach can still succeed when the army cannot feed a distant column.
    private (List<Column> Columns, CampaignCost Cost) SelectWave(List<Column> options, Assault assault, int span, bool reinforcing)
    {
        var account = Force.IsBarbarian ? null : Economy.Budget();
        List<Column>? best = null;
        long value = -1;
        CampaignCost selected = default;
        foreach (int end in options.Select(p => p.Days).Distinct().OrderDescending())
        {
            var plans = new List<Column>(options.Count);
            var cost = new CampaignCost(0, 0, end + ReinforcementWindow, 0);
            foreach (var column in options)
            {
                if (column.Days < end - span || column.Days > end) continue;
                var next = Include(cost, column.Sortie, plans);
                if (account is not null)
                {
                    if (!next.Covered(account)) continue;
                    if (plans.Count > 0 && !next.Covered(account, 2) &&
                        Delivered(plans, assault.Policy) >= assault.Required) continue;
                }
                plans.Add(Schedule(column, end, reinforcing));
                cost = next;
            }
            if (!plans.Any(p => p.Days == end)) continue;
            if (plans.Count == options.Count && plans.All(p => p.Risk is null)) return (plans, cost);
            long credit = Delivered(plans, assault.Policy);
            if (credit < value) continue;
            best = plans;
            value = credit;
            selected = cost;
        }
        return (best ?? [], selected);
    }

    private Column Schedule(Column column, int end, bool reinforcing)
    {
        int wait = column.Wait(end, reinforcing);
        if (wait == column.Command.DepartureDelayDays) return column;
        var command = column.Command with { DepartureDelayDays = wait };
        var home = engine.GetSettlement(command.SettlementId)!;
        var risk = AssessMarch(home.Morale, command.Order.SettlementId!.Value, column.Sortie.Route, command.FormationId,
            command.NavalFormationId, command.Soldiers, command.OfficerIds.Max(id => Abilities[id].Leadership), departureDelay: wait);
        return column with { Sortie = column.Sortie with { Command = command }, Risk = risk };
    }

    // A refusal can change departure dates and even remove the only exposed
    // column. Rebuild a batch only after removing a rejected order.
    private List<(PreparedDeployment Ready, long Credit)> PrepareWave(List<Column> plans, bool reinforcing,
        ref Sortie? cover, out PreparedDeployment? screen)
    {
        var prepared = new List<(PreparedDeployment, long)>(plans.Count);
        screen = null;
        while (plans.Count > 0)
        {
            var batch = engine.PrepareDeployments(context);
            screen = null;
            if (cover is not null && (ScreenDeadline(plans, cover.Command.Order.SettlementId!.Value) < cover.Route.Days ||
                batch.TryPrepare(cover.Command, out screen) != CommandRejection.None)) cover = null;
            prepared.Clear();
            foreach (var plan in plans)
            {
                if (batch.TryPrepare(plan.Command, out var ready) != CommandRejection.None) break;
                prepared.Add((ready!, plan.Credit));
            }
            if (prepared.Count == plans.Count) break;
            Send(null);
            plans.RemoveAt(prepared.Count);
            if (plans.Count == 0) break;
            int end = plans.Max(p => p.Days);
            for (int i = 0; i < plans.Count; i++) plans[i] = Schedule(plans[i], end, reinforcing);
        }
        return prepared;
    }

    private bool LaunchWave(Assault assault, long demand, long expectedRelief, Reserves? reserves)
    {
        var target = assault.Target;
        bool reinforcing = assault.Support.Total > 0;
        int span = ReinforcementWindow + (reinforcing ? 0 : 9);
        var allocations = Allocate(target, assault.Sources, demand, assault.Required);
        if (allocations.Count == 0 || allocations.Sum(a => (long)a.Soldiers) < assault.Required) return false;
        var wave = new AssaultWave(assault.Support.Mix, span, expectedRelief);
        var options = FormColumns(target, allocations, wave, assault.Directed, OffensiveFunds);
        var (plans, cost) = SelectWave(options, assault, span, reinforcing);
        if (plans.Count == 0) return false;

        Sortie? cover = null;
        if (!reinforcing && reserves is { Origins.Count: > 1 } && plans.Count < Math.Min(MaximumWaveSize, limit - attempts))
        {
            cover = PinningAttack(target, reserves, plans, OffensiveFunds - cost.Funds);
            if (cover is not null && !Include(cost, cover, plans).Covered(Economy.Budget())) cover = null;
        }
        var prepared = PrepareWave(plans, reinforcing, ref cover, out var screen);
        if (plans.Count == 0) return false;
        int arrival = plans.Max(p => p.Arrival);
        long total = Delivered(plans, assault.Policy, cover);
        int deadline = plans.Min(p => p.Arrival) + ReinforcementWindow;
        var support = Committed(target, deadline);
        long required = assault.Policy.MinimumWave(Defense(target, deadline)) - support.Total;
        if (total <= 0 || total < required) return false;
        if (screen is null && !reinforcing && !Force.IsBarbarian && arrival >= 3 * ReinforcementWindow &&
            !plans.Any(p => p.Sortie.Occupation || p.Command.Waypoint is not null) &&
            StageAssault(target, prepared, arrival, OffensiveFunds - plans.Sum(p => Cost(p.Command))) is { } staging)
            prepared = staging;
        if (screen is not null && (!More || !Send(screen.Command, screen))) return false;
        foreach (var (ready, credit) in prepared)
        {
            if (!More || total < required || engine.GetSettlement(target.Id) is not { } current || !Target(current)) break;
            long sequence = World.Simulation.NextSequence;
            var command = ready.Command with { CommandId = SimulationIdentity.Command(sequence, Owner), Sequence = sequence };
            if (!Send(command, ready)) total -= credit;
        }
        return true;
    }
}
