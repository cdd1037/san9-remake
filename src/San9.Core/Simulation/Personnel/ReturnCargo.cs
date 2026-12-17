using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record ReturnCargo([property: JsonRequired] GiftOffer Offer, [property: JsonRequired] bool Refused);
public sealed record ReturnCargoDeliveredEvent(GameClock Clock, Guid TaskId, int OfficerId, int ForceId,
    int DestinationId, int? CorpsId, ResourceKind Resource, uint Amount, uint Received) : DomainEvent;
public sealed record ReturnCargoLostEvent(GameClock Clock, Guid TaskId, int OfficerId, int ForceId,
    ResourceKind Resource, uint Amount, string Reason) : DomainEvent;

internal static class ReturningResources
{
    internal static ReturnCargo? From(PersistentTask task) => task.ReturnCargo ?? (task.Gift is { Offer.Kind: not GiftKind.Treasure } gift
        ? new(gift.Offer, Refused: false) : null);

    internal static void Lose(WorldMutation world, PersistentTask task, string reason, List<DomainEvent> events)
    {
        // A treasure remains a single real item and follows its holder's fate.
        if (From(task)?.Offer is { Kind: not GiftKind.Treasure } offer)
            events.Add(new ReturnCargoLostEvent(world.Clock, task.Id, task.OfficerId, task.ForceId, offer.Resource, offer.Amount, reason));
    }

    internal static void Deliver(WorldMutation world, PersistentTask task, List<DomainEvent> events)
    {
        if (task.ReturnCargo is not { } cargo) return;
        var offer = cargo.Offer;
        if (offer.TreasureId is int id)
        {
            if (world.Treasures.TryGetValue(id, out var item) && item.HolderId == task.OfficerId &&
                world.Forces[task.ForceId].LeaderId is int leader && leader != task.OfficerId)
                PersonnelTreasures.Transfer(world, item, leader, task.ForceId, "gift-returned", events);
            return;
        }
        int? corps = world.Settlements[task.OriginSettlementId].CorpsId;
        var account = ResourceAccounts.Resolve(world, task.ForceId, cargo.Refused ? corps : null);
        uint received = Math.Min(offer.Amount, ResourceAccounts.Receivable(world, account, offer.Resource));
        ResourceAccounts.Change(world, account, offer.Resource, offer.Amount, "gift-returned", task.OfficerId, events);
        events.Add(new ReturnCargoDeliveredEvent(world.Clock, task.Id, task.OfficerId, task.ForceId, task.OriginSettlementId,
            corps, offer.Resource, offer.Amount, received));
    }
}
