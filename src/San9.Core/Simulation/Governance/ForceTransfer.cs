using San9.Core.Domain;

namespace San9.Core.Simulation;

// Shared ownership operations. Event-specific eligibility, personnel outcomes and rewards
// remain with their rule; callers publish the complete change in one world transaction.
internal static class ForceTransfer
{
    internal static void CancelTasks(WorldMutation world, int force, SimulationRules rules, string reason, List<DomainEvent> events, bool afterDailyCommands)
    {
        bool Affected(PersistentTask task) => task.ForceId == force || DiplomacyJourney.TargetForce(task) == force ||
            task.Journey?.Gossip is { } gossip && (gossip.FirstTargetForceId == force || gossip.SecondTargetForceId == force) ||
            task.AttackRequest is { } request && world.Settlements.TryGetValue(request.TargetSettlementId, out var target) &&
                target.OwnerId == force;
        foreach (var task in world.Simulation.Tasks.Where(Affected)
            .OrderBy(t => t.Sequence).ThenBy(t => t.Id).ToArray())
        {
            TaskCancellation.Apply(world, task, reason, events, preserveCargo: task.ForceId != force && task.Journey is not null);
            if (task.ForceId == force) ReinforcementTransport.Disband(world, task, reason, events);
            else if (task.Journey is not null) PersonnelReturns.Start(world, task, rules.Personnel, events, afterDailyCommands, interrupted: true);
        }
    }

    internal static int[] Settlements(WorldMutation world, int force, int recipient, int? root, List<DomainEvent> events)
    {
        var places = world.Settlements.Values.Where(s => s.OwnerId == force).OrderBy(s => s.Id).ToArray();
        foreach (var place in places)
        {
            world.Replace(place with { OwnerId = recipient, CorpsId = root });
            events.Add(new SettlementTransferredEvent(world.Clock, place.Id, force, recipient));
        }
        return places.Select(s => s.Id).ToArray();
    }

    internal static (long Removed, uint Received) Treasury(WorldMutation world, int force, int recipient,
        ResourceKind resource, int divisor, string reason, int? source, List<DomainEvent> events)
    {
        var accounts = world.Corps.Values.Where(c => c.OwnerId == force).OrderBy(c => c.Id)
            .Select(c => new ResourceAccount(ResourceOwnerKind.Corps, c.Id)).ToArray();
        long total = accounts.Sum(a => (long)ResourceAccounts.Balance(world, a, resource));
        foreach (var account in accounts) ResourceAccounts.Change(world, account, resource,
            -(long)ResourceAccounts.Balance(world, account, resource), reason, source, events);
        var target = ResourceAccounts.Resolve(world, recipient, null);
        uint received = (uint)Math.Min(total / divisor, ResourceAccounts.Receivable(world, target, resource));
        ResourceAccounts.Change(world, target, resource, total / divisor, reason, source, events);
        return (total, received);
    }

    internal static void ReconcileOrders(WorldMutation world, MilitaryRulebook? rules, List<DomainEvent> events)
    {
        if (rules is null) return;
        foreach (var unit in world.Units.Values.OrderBy(u => u.Id).ToArray())
        {
            bool main = unit.Order?.IsAttack == true && MilitaryDiplomacy.TargetOwner(world, unit.Order) == unit.OwnerId;
            bool temporary = unit.EngagementTargetId is int other && world.Units[other].OwnerId == unit.OwnerId;
            if (main || temporary) MilitaryOrders.ResolveOrder(world, unit, rules, events);
        }
    }
}
