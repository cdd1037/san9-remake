using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record GrantTreasureCommand(Guid CommandId, int IssuerId, long Sequence, int TreasureId, int OfficerId)
    : GameCommand(CommandId, IssuerId, Sequence);
public sealed record ConfiscateTreasureCommand(Guid CommandId, int IssuerId, long Sequence, int TreasureId)
    : GameCommand(CommandId, IssuerId, Sequence);
public sealed record TreasureTransferredEvent(GameClock Clock, int ForceId, int TreasureId, int PreviousHolderId,
    int HolderId, string Reason) : DomainEvent;

internal static class PersonnelTreasures
{
    internal static CommandRejection GrantEligibility(WorldMutation world, GrantTreasureCommand command, SimulationRules rules)
    {
        if (!world.Treasures.TryGetValue(command.TreasureId, out var item) || !rules.Treasures.Items.ContainsKey(command.TreasureId))
            return CommandRejection.UnknownTreasure;
        if (!world.Officers.TryGetValue(command.OfficerId, out var recipient)) return CommandRejection.UnknownPerson;
        var force = world.Forces[command.IssuerId];
        if (force.LeaderId is null || item.HolderId != force.LeaderId) return CommandRejection.TreasureUnavailable;
        if (!AppointmentRules.IsSubordinate(recipient, force))
            return CommandRejection.PersonUnavailable;
        return TransferEligibility(world, item, rules, recipient);
    }

    internal static CommandRejection Grant(WorldMutation world, GrantTreasureCommand command,
        SimulationRules rules, List<DomainEvent> events)
    {
        var rejection = GrantEligibility(world, command, rules);
        if (rejection != CommandRejection.None) return rejection;
        var item = world.Treasures[command.TreasureId];
        var recipient = world.Officers[command.OfficerId];
        Transfer(world, item, recipient.Id, command.IssuerId, "grant", events);
        int loyalty = (int)Math.Min(255L, (long)recipient.Loyalty + rules.Treasures.Items[item.Id].LoyaltyBonus);
        RecruitmentRules.SetLoyalty(world, recipient.Id, command.IssuerId, loyalty, "treasure-granted", events);
        return CommandRejection.None;
    }

    internal static CommandRejection ConfiscateEligibility(WorldMutation world, ConfiscateTreasureCommand command, SimulationRules rules)
    {
        if (!world.Treasures.TryGetValue(command.TreasureId, out var item) || !rules.Treasures.Items.ContainsKey(command.TreasureId))
            return CommandRejection.UnknownTreasure;
        var force = world.Forces[command.IssuerId];
        if (force.LeaderId is not int ruler || item.HolderId is not int holder)
            return CommandRejection.TreasureUnavailable;
        var person = world.Officers[holder];
        if (!AppointmentRules.IsSubordinate(person, force) &&
            !AppointmentRules.DetainedAtPost(person, command.IssuerId,
                person.SettlementId is int place ? world.Settlements.GetValueOrDefault(place) : null))
            return CommandRejection.PersonUnavailable;
        return TransferEligibility(world, item, rules, world.Officers[ruler]);
    }

    internal static CommandRejection Confiscate(WorldMutation world, ConfiscateTreasureCommand command,
        SimulationRules rules, List<DomainEvent> events)
    {
        var rejection = ConfiscateEligibility(world, command, rules);
        if (rejection != CommandRejection.None) return rejection;
        var item = world.Treasures[command.TreasureId];
        int? ruler = world.Forces[command.IssuerId].LeaderId;
        int holder = item.HolderId!.Value;
        var person = world.Officers[holder];
        Transfer(world, item, ruler!.Value, command.IssuerId, "confiscate", events);
        int loyalty = (int)Math.Max(0L, person.LoyaltyTo(command.IssuerId) - 3L * rules.Treasures.Items[item.Id].LoyaltyBonus / 2);
        RecruitmentRules.SetLoyalty(world, holder, command.IssuerId, loyalty, "treasure-confiscated", events);
        return CommandRejection.None;
    }

    internal static CommandRejection TransferEligibility(WorldMutation world, TreasureState item,
        SimulationRules rules, OfficerState? recipient = null)
    {
        if (AppointmentRules.IsGiftCargo(world.Simulation.Tasks, item.Id)) return CommandRejection.TreasureUnavailable;
        var holder = world.Officers[item.HolderId!.Value];
        if (holder.UnitId is not int id || !holder.IsServing || recipient?.UnitId == id && recipient.IsServing)
            return CommandRejection.None;
        if (rules.Treasures.Items[item.Id].TacticId is not int tactic || rules.Military is not { } military ||
            !RequiresTactic(world.Units[id], military, tactic)) return CommandRejection.None;

        // Other members keep all their sources. Only the holder loses the item under review.
        var others = world.ServingUnitMembers(id).Where(p => p.Id != holder.Id).Select(p => p.Id);
        bool retained = holder.LearnedTactics.Contains(tactic) ||
            world.HeldTreasures(holder.Id).Any(t => t.Id != item.Id && rules.Treasures.Items[t.Id].TacticId == tactic) ||
            MilitaryTactics.HasTactic(world, world.Units[id].OwnerId, others, tactic, rules.Treasures);
        return retained ? CommandRejection.None : CommandRejection.MissingFormationTactic;
    }

    private static bool RequiresTactic(UnitState unit, MilitaryRulebook military, int tactic)
    {
        bool RequiredBy(int? formation) => formation is int f && military.Formations[f].RequiredTacticId == tactic;
        return RequiredBy(unit.FormationId) || RequiredBy(unit.NavalFormationId) ||
            unit.EffectiveOrder?.Construction is { } plan && military.Facilities[plan.FacilityTypeId].RequiredTacticId == tactic;
    }

    internal static void Drop(WorldMutation world, TreasureState item, int? regionId, List<DomainEvent> events)
    {
        int previousHolderId = item.HolderId!.Value;
        if (regionId is int region) world.Replace(item with { Placement = new RegionTreasurePlacement(region) });
        else world.RemoveTreasure(item.Id);
        events.Add(new TreasureDroppedEvent(world.Clock, item.Id, previousHolderId));
    }

    internal static void Transfer(WorldMutation world, TreasureState item, int recipientId, int forceId, string reason,
        List<DomainEvent> events)
    {
        int previous = item.HolderId!.Value;
        world.Replace(item with { Placement = new OfficerTreasurePlacement(recipientId) });
        events.Add(new TreasureTransferredEvent(world.Clock, forceId, item.Id, previous, recipientId, reason));
        if (!world.Officers.TryGetValue(previous, out var person) || person.EquippedTacticId is not int selected ||
            !world.TreasureRules.Items.TryGetValue(item.Id, out var rule) || rule.TacticId != selected) return;
        if (person.LearnedTactics.Contains(selected) || world.HasTreasureTactic(previous, selected, world.TreasureRules) ||
            person.OwnerId is int owner && world.Forces.TryGetValue(owner, out var force) && force.ProvidedTactics.Contains(selected)) return;
        world.Replace(person with { EquippedTacticId = null });
        events.Add(new TacticSelectedEvent(world.Clock, previous, null));
    }
}
