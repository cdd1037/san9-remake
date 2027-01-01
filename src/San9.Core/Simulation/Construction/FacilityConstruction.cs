using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record ConstructFacilityCommand(Guid CommandId, int IssuerId, long Sequence, int SettlementId,
    ImmutableArray<int> OfficerIds, uint Soldiers, int RegionId, int FacilityTypeId, WorldPosition Position)
    : GameCommand(CommandId, IssuerId, Sequence)
{
    [JsonRequired] public UnitPolicies Policies { get; init; } = new();
    [JsonRequired] public WorldPosition? Waypoint { get; init; }
}
public sealed record FacilityConstructionChangedEvent(GameClock Clock, int SettlementId, int UnitId, string Phase,
    int Durability, [property: JsonRequired] FacilityOccurrence? Occurrence) : DomainEvent, ISettlementResult
{
    [JsonRequired] public required SettlementState? Result { get; init; }
}

public sealed record FacilityOccurrence(int ForceId, int FacilityTypeId, int CityId, WorldPosition Position);

internal static class FacilityConstruction
{
    private sealed record Preparation(DeployUnitCommand Deployment, ResourceAccount Account, int Cost);
    internal static CommandRejection Eligibility(WorldMutation world, ConstructFacilityCommand command, SimulationRules rules) =>
        Prepare(world, command, rules, out _);

    internal static CommandRejection Start(WorldMutation world, ConstructFacilityCommand command, SimulationRules rules,
        List<DomainEvent> events)
    {
        var rejection = Prepare(world, command, rules, out var preparation);
        if (rejection != CommandRejection.None) return rejection;
        int unitId = (int)world.Simulation.NextUnitId;
        rejection = MilitaryMovement.Deploy(world, preparation!.Deployment, rules.Military, rules.Governance,
            rules.Treasures, events, UnitPurpose.Construction);
        if (rejection != CommandRejection.None) return rejection;
        ResourceAccounts.Change(world, preparation.Account, ResourceKind.Money, -preparation.Cost, "facility-construction", command.RegionId, events, true);
        events.Add(new FacilityConstructionChangedEvent(world.Clock, command.RegionId, unitId, "ordered", 0, new(command.IssuerId, command.FacilityTypeId, rules.Personnel.RegionCities[command.RegionId], command.Position)) { Result = null });
        return CommandRejection.None;
    }

    private static CommandRejection Prepare(WorldMutation world, ConstructFacilityCommand command, SimulationRules rules,
        out Preparation? preparation)
    {
        preparation = null;
        if (rules.Military is not { ConstructionFormations: { } pair } military || !military.Facilities.TryGetValue(command.FacilityTypeId, out var type) ||
            !military.ConstructionSites.TryGetValue((command.RegionId, command.Position), out var site) ||
            !world.Settlements.TryGetValue(command.SettlementId, out var home) || home.OwnerId != command.IssuerId ||
            world.AllSettlements.TryGetValue(command.RegionId, out var reserved) && reserved.IsDormant ||
            command.OfficerIds.IsDefaultOrEmpty || command.OfficerIds.Any(id => !world.Officers.ContainsKey(id)) ||
            !ConstructionPlacement.IsAvailable(site, type, military, rules.Personnel.RegionCities,
                world.Settlements.Values, world.Units.Values) ||
            ConstructionPlacement.ReservedRegions(world.Units.Values, command.IssuerId).Contains(command.RegionId))
            return CommandRejection.InvalidTask;
        if (type.RequiredTacticId is int required && !MilitaryTactics.HasTactic(world, command.IssuerId, command.OfficerIds, required, rules.Treasures))
            return CommandRejection.TacticUnavailable;
        int qualified = type.CostReductionTacticId is int discount ? command.OfficerIds.Count(id =>
            MilitaryTactics.HasTactic(world, command.IssuerId, [id], discount, rules.Treasures)) : 0;
        int cost = type.Cost(qualified);
        var account = ResourceAccounts.Resolve(world, command.IssuerId, home.CorpsId);
        if (ResourceAccounts.Balance(world, account, ResourceKind.Money) < cost) return CommandRejection.InsufficientFunds;
        var plan = new ConstructionPlan(command.RegionId, type.Id, command.Position);
        if (world.Simulation.NextUnitId > int.MaxValue) return CommandRejection.ResourceOverflow;
        var deployment = new DeployUnitCommand(command.CommandId, command.IssuerId, command.Sequence, home.Id,
            command.OfficerIds, command.Soldiers, pair.LandFormationId, new(MilitaryOrderKind.Construct, null, null) { Construction = plan })
            { Policies = command.Policies, NavalFormationId = pair.NavalFormationId, Waypoint = command.Waypoint };
        var rejection = MilitaryMovement.PrepareDeployment(world, deployment, military, rules.Governance, rules.Treasures,
            UnitPurpose.Construction, 0, 0, out var prepared);
        if (rejection != CommandRejection.None) return rejection;
        if (military.Travel(pair.LandFormationId, pair.NavalFormationId, command.Soldiers).AreaAt(prepared!.Start)
            .Overlaps(military.FacilityArea(command.Position, type.Id)))
            return CommandRejection.NoDestination;
        preparation = new(deployment, account, cost);
        return CommandRejection.None;
    }

    internal static void Cancel(WorldMutation world, int unitId, List<DomainEvent> events)
    {
        foreach (var place in world.Settlements.Values.Where(s => s.Facility?.BuilderUnitId == unitId).ToArray())
        {
            world.Replace(place with { IsDestroyed = true, OwnerId = null, CorpsId = null, Durability = 0, Soldiers = 0,
                Wounded = 0, Morale = 0, ConfusionDaysRemaining = 0, Facility = place.Facility! with { BuilderUnitId = null } });
            events.Add(new FacilityConstructionChangedEvent(world.Clock, place.Id, unitId, "cancelled", 0, null) { Result = world.Settlements[place.Id] });
            MilitaryOrders.RemoveTarget(world, place.Id, true, events);
        }
    }

    internal static bool CanContinue(IWorldQuery world, UnitState unit, MilitaryRulebook military,
        IReadOnlyDictionary<int, int> regionCities, TreasureRulebook treasures)
    {
        if (unit.EffectiveOrder?.Construction is not { } plan ||
            !military.Facilities.TryGetValue(plan.FacilityTypeId, out var type) ||
            unit.CommanderId is not int commander || !world.Officers.TryGetValue(commander, out var leader) ||
            !leader.IsServing || leader.UnitId != unit.Id || leader.OwnerId != unit.OwnerId ||
            !regionCities.TryGetValue(plan.RegionId, out int cityId) ||
            !world.Settlements.TryGetValue(cityId, out var city) || city.Kind != SettlementKind.City || city.IsDestroyed || city.Durability == 0 ||
            type.RequiredTacticId is int required && !MilitaryTactics.HasTactic(world, unit.OwnerId,
                world.ServingUnitMembers(unit.Id).Select(p => p.Id), required, treasures)) return false;
        var existing = world.Settlements.GetValueOrDefault(plan.RegionId);
        if (existing is { IsDestroyed: false })
            return existing.Facility?.BuilderUnitId == unit.Id && existing.OwnerId == unit.OwnerId;
        return military.ConstructionSites.TryGetValue((plan.RegionId, plan.Position), out var site) &&
            site.FacilityIds.Contains(plan.FacilityTypeId);
    }

    internal static void MoveBuilders(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        if (rules.Military is not { } military) return;
        foreach (var unit in world.Units.Values.Where(u => u.EffectiveOrder?.Construction is not null).OrderBy(u => u.Id))
        {
            if (unit.Condition == UnitCondition.Confused ||
                !CanContinue(world, unit, military, rules.Personnel.RegionCities, rules.Treasures)) continue;
            var movement = MilitaryNavigation.Advance(world, unit, unit.Id, military, MilitaryNavigation.Budget(unit, military));
            MilitaryNavigation.Commit(world, unit, movement, military, events);
        }
    }

    internal static void AdvanceDay(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        if (rules.Military is not { } military) return;
        foreach (int id in world.Units.Values.Where(u => u.Order?.Construction is not null).Select(u => u.Id).Order())
        {
            var unit = world.Units[id];
            if (unit.EffectiveOrder?.Construction is not { } plan) continue;
            if (!CanContinue(world, unit, military, rules.Personnel.RegionCities, rules.Treasures))
            {
                MilitaryOrders.ReturnAfterTask(world, unit, military, events, "construction-target-invalid");
                continue;
            }
            if (unit.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits) ||
                unit.ActiveEngagement || unit.PassiveEngagement || unit.ActiveWaypoint is not null) continue;
            // Combat can change the footprint or suspend the day. Recheck arrival without taking another step.
            var travel = military.Travel(unit);
            var goal = MilitaryNavigation.Destination(world, military, unit, travel);
            if (!travel.Map.ArrivalTest(goal, travel.Shape, [])(unit.Position)) continue;
            var type = military.Facilities[plan.FacilityTypeId];
            var existing = world.Settlements.GetValueOrDefault(plan.RegionId);
            var leader = world.Officers[unit.CommanderId!.Value];
            if (existing is null || existing.IsDestroyed)
            {
                if (!ConstructionPlacement.IsAvailable(military.ConstructionSites[(plan.RegionId, plan.Position)],
                    type, military, rules.Personnel.RegionCities, world.Settlements.Values, world.Units.Values.Where(u => u.Id != id))) continue;
                int durability = type.DailyProgress(unit.Soldiers, world.Abilities(leader).Leadership, type.MaxDurability - 1);
                var place = new SettlementState(plan.RegionId, unit.OwnerId, 0, durability, type.MaxDurability, unit.Morale, 0, 0, 0, 0, 0)
                {
                    Kind = SettlementKind.Facility, CorpsId = unit.CorpsId, CanHostPersons = false,
                    SoldierCapacity = type.SoldierCapacity, ConsumesFood = type.ConsumesFood,
                    Facility = new(type.Id, plan.Position, id)
                };
                if (existing is null) world.AddSettlement(place); else world.Replace(place);
                events.Add(new FacilityConstructionChangedEvent(world.Clock, place.Id, id, "started", durability, new(unit.OwnerId, type.Id, rules.Personnel.RegionCities[plan.RegionId], plan.Position)) { Result = world.Settlements[place.Id] });
                Grow(world, unit, type, military, true, events);
                // A rival may already have taken its turn or be temporarily following a different effective order.
                foreach (var rival in world.OrderedUnits.Where(u => u.Id != id && u.Order?.Construction?.RegionId == plan.RegionId).ToArray())
                    MilitaryOrders.ReturnAfterTask(world, rival, military, events, "construction-target-invalid");
                continue;
            }
            int next = existing.Durability + type.DailyProgress(unit.Soldiers, world.Abilities(leader).Leadership,
                existing.MaxDurability - existing.Durability);
            bool complete = next == existing.MaxDurability;
            world.Replace(existing with { Durability = next, CanHostPersons = complete && type.CanHostPersons,
                Facility = existing.Facility! with { BuilderUnitId = complete ? null : id } });
            events.Add(new FacilityConstructionChangedEvent(world.Clock, existing.Id, id, complete ? "completed" : "progress", next, new(unit.OwnerId, type.Id, rules.Personnel.RegionCities[plan.RegionId], plan.Position)) { Result = world.Settlements[existing.Id] });
            Grow(world, unit, type, military, complete, events);
            if (!complete) continue;
            unit = world.Units[id];
            if (type.CanHostPersons)
            {
                MilitaryOrders.ChangeOrder(world, unit, new(MilitaryOrderKind.Return, null, existing.Id), events, "construction-completed-entry");
                MilitaryMovement.Absorb(world, world.Units[id], existing.Id, rules.Governance, rules.Personnel, military, events);
            }
            else
            {
                MilitaryOrders.ReturnAfterTask(world, unit, military, events, "construction-completed");
            }
        }
    }

    private static void Grow(WorldMutation world, UnitState unit, FacilityRule type, MilitaryRulebook military,
        bool milestone, List<DomainEvent> events)
    {
        if (type.ConstructionGrowthTacticId is not int tacticId) return;
        var tactic = military.Tactics[tacticId];
        var members = world.Officers.Values.Where(p => p.IsServing && p.OwnerId == unit.OwnerId && p.UnitId == unit.Id)
            .OrderBy(p => p.Id).ToArray();
        if (members.Length == 0) return;
        if (milestone)
        {
            var actor = members[(int)(world.NextRandom("military-construction-growth-member") % (uint)members.Length)];
            OfficerAbilityGrowth.TryIncrease(world, actor.Id, OfficerAbility.Leadership, "military-construction-growth", events);
        }
        foreach (var member in members)
        {
            OfficerTacticGrowth.Increase(world, member.Id, tactic.Category!.Value, milestone ? 3 : 1, events);
            if (milestone) OfficerTacticGrowth.TryLearn(world, member.Id, tactic, "military-construction-learning", events);
        }
    }
}
