using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class DiplomacySettlement
{
    internal static CompensationOffer TreasureQuote(WorldMutation world, int requester, int target, SimulationRules rules)
    {
        if (world.Forces[requester].LeaderId is int ruler && world.Forces[target].LeaderId is int recipient)
        {
            foreach (int id in DiplomacyTreasures.Candidates(world.HeldTreasures(ruler), rules.Treasures, ruler, recipient))
            {
                var offer = new CompensationOffer(CompensationKind.Treasure, 0, null, id);
                if (Payable(world, requester, target, offer, rules)) return offer;
            }
        }
        return new(CompensationKind.Refuse, 0, null, null);
    }

    // Validate the actual offer against current ownership and payment ability. This is separate
    // from the AI's willingness to accept and from its automatic choice of an offer.
    internal static bool Payable(WorldMutation world, int requester, int target, CompensationOffer offer,
        SimulationRules rules)
    {
        if (!offer.IsValid || requester == target || !world.Forces.TryGetValue(requester, out var source) || source.IsEliminated ||
            !world.Forces.TryGetValue(target, out var recipient) || recipient.IsEliminated) return false;
        return offer.Kind switch
        {
            CompensationKind.Free => true,
            CompensationKind.Prisoner => PrisonerCompensation.IsHeld(world, offer.PrisonerId!.Value, target, requester),
            CompensationKind.Money => ResourceAccounts.Root(world, source.Id).Treasury.Money >= offer.Money,
            CompensationKind.Treasure => source.LeaderId is int ruler && recipient.LeaderId is int targetRuler &&
                world.Officers[ruler].IsServing && world.Officers[targetRuler].IsServing &&
                world.Treasures.TryGetValue(offer.TreasureId!.Value, out var item) && item.HolderId == ruler &&
                rules.Treasures.Items.ContainsKey(item.Id) &&
                PersonnelTreasures.TransferEligibility(world, item, rules) == CommandRejection.None,
            _ => false
        };
    }

    internal static bool OfferValid(WorldMutation world, int requester, int target, CompensationOffer offer, SimulationRules rules) =>
        offer.Kind == CompensationKind.Refuse ? offer.IsValid :
        Payable(world, requester, target, offer, rules) &&
        (offer.PrisonerId is not int prisoner || PrisonerReturnDiplomacy.CanRecover(world, prisoner, rules));

    internal static (uint Received, uint Spent) Pay(WorldMutation world, PersistentTask task, int targetForce,
        CompensationOffer offer, SimulationRules rules, string reason, List<DomainEvent> events)
    {
        uint received = 0;
        if (offer.PrisonerId is int prisoner) Recover(world, task, prisoner, rules, events);
        if (offer.Kind == CompensationKind.Money)
        {
            var source = ResourceAccounts.Resolve(world, task.ForceId, null);
            var target = ResourceAccounts.Resolve(world, targetForce, null);
            received = Math.Min(offer.Money, ResourceAccounts.Receivable(world, target, ResourceKind.Money));
            ResourceAccounts.Change(world, source, ResourceKind.Money, -(long)offer.Money, reason, task.OfficerId, events, true);
            ResourceAccounts.Change(world, target, ResourceKind.Money, offer.Money, reason, task.OfficerId, events);
        }
        if (offer.Kind == CompensationKind.Treasure)
            PersonnelTreasures.Transfer(world, world.Treasures[offer.TreasureId!.Value], world.Forces[targetForce].LeaderId!.Value,
                task.ForceId, reason, events);
        return (received, offer.Money - received);
    }

    internal static void Recover(WorldMutation world, PersistentTask task, int id, SimulationRules rules, List<DomainEvent> events)
    {
        var person = world.Officers[id];
        var position = person.UnitId is int unit ? world.Units[unit].Position : (WorldPosition?)null;
        int origin = person.SettlementId ?? rules.Military!.RegionAt(position!.Value)!.Value;
        var result = PrisonerRelease.Depart(world, id, origin, task.Sequence,
            PrisonerDepartureKind.Recovered, null, rules.Personnel, rules.Economy, events, position);
        if (result != CommandRejection.None) throw new InvalidOperationException("Prisoner recovery failed after validation.");
    }

    internal static void Grow(WorldMutation world, int officer, List<DomainEvent> events)
    {
        var actor = world.Officers[officer];
        OfficerAbilityGrowth.TryIncrease(world, actor.Id, OfficerAbility.Politics, "diplomacy-politics-growth", events);
    }
}
