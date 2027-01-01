using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record OfficerEscapedBattleEvent(GameClock Clock, int OfficerId, int? PreviousUnitId, OfficerPosting Result)
    : OfficerPostingEvent(Clock, OfficerId, Result);

internal static class BattlePersonnel
{
    // The city probability gate and the actual return destination are separate inputs.
    internal static bool Resolve(WorldMutation world, int officerId, BattleSource captor, int? retreatSettlementId,
        int nearbyAttackers, BattleRank rank, bool hasEscapeMount, bool doublesCapture,
        PersonnelRulebook places, List<DomainEvent> events,
        bool hasRetreatCity, WorldPosition origin, MilitaryRulebook military)
    {
        if (!world.Officers.TryGetValue(officerId, out var person) || !person.IsServing || person.OwnerId is null ||
            !captor.IsCombatant(world) || captor.Owner(world) == person.OwnerId)
            throw new ArgumentException("Invalid battle personnel participants.");
        if (retreatSettlementId is int id && (!world.Settlements.TryGetValue(id, out var retreat) ||
            retreat.OwnerId != person.OwnerId || !retreat.CanHostPersons || retreat.Durability <= 0))
            throw new ArgumentException("Invalid retreat destination.");
        var abilities = world.Abilities(person);
        int captureAbility = world.Companion.UseHighestAbilityForCapture
            ? Math.Max(Math.Max(abilities.Leadership, abilities.War), Math.Max(abilities.Intelligence, abilities.Politics))
            : abilities.War;
        int chance = BattleCaptureRules.Chance(captureAbility, nearbyAttackers, rank,
            hasRetreatCity, hasEscapeMount, doublesCapture, world.Companion.NoRetreatCaptureBonus);
        bool exempt = world.Forces[person.OwnerId.Value].IsBarbarian || world.Forces[captor.Owner(world)].IsBarbarian ||
            captor.IsSettlement && !world.ServingSettlementMembers(captor.Id).Any(p => p.OwnerId == captor.Owner(world));
        bool captured = !exempt && (chance == 100 || chance > 0 && (int)(world.NextRandom("battle-personnel-capture") % 100) < chance);
        if (captured)
            PersonnelTransitions.Capture(world, officerId, captor.IsSettlement ? captor.Id : null,
                captor.IsSettlement ? null : captor.Id, places, events);
        else
        {
            if (retreatSettlementId is int destination) Escape(world, officerId, destination, places, events, origin, military);
            else
            {
                Displace(world, officerId, origin, places, military, events);
            }
        }
        return captured;
    }

    internal static void Displace(WorldMutation world, int officerId, WorldPosition origin, PersonnelRulebook places,
        MilitaryRulebook military, List<DomainEvent> events)
    {
        var person = world.Officers[officerId];
        int? originPlace = person.UnitId is null ? person.SettlementId ?? person.RegionId : military.RegionAt(origin);
        DisplaceAtPlace(world, officerId, originPlace, places, events);
    }

    internal static void DisplaceAtPlace(WorldMutation world, int officerId, int? originPlace, PersonnelRulebook places,
        List<DomainEvent> events)
    {
        var person = world.Officers[officerId];
        if (person.OwnerId is int owner && world.Forces[owner].IsBarbarian &&
            (!world.Companion.PreserveBarbarianOfficersOnElimination || ForceLifecycle.HasCity(world, owner)))
        {
            OfficerDeath.Remove(world, officerId, OfficerDeathCause.NoRetreat, places, events, world.CurrentDateCountdownConsumed,
                out int? treasureDropRegionId);
            OfficerDeath.SettleTreasures(world, officerId, null, treasureDropRegionId, events);
            return;
        }
        PlaceAsFree(world, officerId, originPlace, places, events);
    }

    internal static void PlaceAsFree(WorldMutation world, int officerId, int? originPlace, PersonnelRulebook places,
        List<DomainEvent> events)
    {
        var person = world.Officers[officerId];
        var candidates = originPlace is int place ? PersonnelRelocation.Destinations(world, place, places) : [];
        int? destination = candidates.Length == 0 ? null : candidates[world.NextRandom("battle-personnel-placement") % (ulong)candidates.Length];
        PersonnelTransitions.CancelMissions(world, officerId, "battle-no-return-home", events, places, world.CurrentDateCountdownConsumed);
        if (destination is not null && person.OwnerId is int previousOwner)
            RecruitmentRules.SetLoyalty(world, officerId, previousOwner, Math.Min(45, person.LoyaltyTo(previousOwner)), "battle-displacement", events);
        // An empty geographic pool has no random destination. Retain the last geographic location
        // while clearing references to the disappearing army; never invent a nearest-world teleport.
        int? location = destination ?? originPlace;
        if (location is int id) PersonnelTransitions.DiscoverDetached(world, officerId, id, events);
        else BattleAftermath.Detach(world, world.Officers[officerId], null, events);
        world.Replace(world.Officers[officerId] with { TacticCooldown = 0, Status = OfficerStatus.Free });
    }

    internal static void Escape(WorldMutation world, int officerId, int destination, PersonnelRulebook places,
        List<DomainEvent> events, WorldPosition origin, MilitaryRulebook military)
    {
        var person = world.Officers[officerId];
        int? corps = PersonnelLocations.ReturnCorps(world, person);
        if (!world.Settlements.TryGetValue(destination, out var home) || home.OwnerId != person.OwnerId ||
            home.IsDestroyed || !home.CanHostPersons || home.Durability == 0) throw new ArgumentException("Invalid escape destination.");
        PersonnelTransitions.CancelMissions(world, officerId, "person-escaped-battle", events, places,
            world.CurrentDateCountdownConsumed, preservePersonTargets: true);
        world.Replace(world.Officers[officerId] with { UnitId = null, SettlementId = destination, RegionId = null,
            Status = person.Status == OfficerStatus.Captive
                ? world.Forces[person.OwnerId!.Value].LeaderId == person.Id ? OfficerStatus.Ruler : OfficerStatus.Serving
                : person.Status, Acted = true, IsCommander = false,
            TacticCooldown = 0 });
        var context = new PersonnelReturnContext("system", person.OwnerId!.Value, world.Simulation.NextSequence);
        world.SetSimulation(world.Simulation with { NextSequence = checked(world.Simulation.NextSequence + 1) });
        PersonnelReturns.Schedule(world, context, officerId, destination, destination,
            BattleRetreat.Days(origin, military.Place(home).Position), world.CurrentDateCountdownConsumed, events,
            new(origin, military.Place(home).Position, false), true, corps);
        events.Add(new OfficerEscapedBattleEvent(world.Clock, officerId, person.UnitId, OfficerPosting.Capture(world.Officers[officerId])));
    }

    internal static void ResumeReturn(WorldMutation world, PersistentTask task, SimulationRules rules, List<DomainEvent> events,
        int? previousCorps = null)
    {
        if (task.Journey?.ReturnLeg?.FieldTravel != true || rules.Military is null)
        {
            PersonnelReturns.Start(world, task, rules.Personnel, events, world.CurrentDateCountdownConsumed,
                interrupted: true, previousCorps: previousCorps);
            return;
        }
        var person = world.Officers[task.OfficerId];
        if (!person.IsServing || person.OwnerId != task.ForceId)
        {
            ReturningResources.Lose(world, task, "cargo-executor-lost", events);
            ReinforcementTransport.Disband(world, task, "reinforcement-executor-lost", events);
            return;
        }
        var origin = task.Journey.Route.Destination;
        var home = BattleRetreat.Destination(world, person, origin, task.Journey.DestinationPlaceId, rules.Military!,
            preferredCorps: previousCorps ?? task.Journey.ReturnLeg.CorpsId);
        if (home is null)
        {
            ReturningResources.Lose(world, task, "cargo-no-home", events);
            ReinforcementTransport.Disband(world, task, "reinforcement-no-home", events);
            Displace(world, person.Id, origin, rules.Personnel, rules.Military!, events);
            return;
        }
        int days = BattleRetreat.Days(origin, rules.Military!.Place(home).Position);
        int remaining = Math.Max(0, task.Journey.ReturnLeg.CountdownDays -
            PersonnelJourneyTiming.ElapsedDays(task, world.Clock, world.CurrentDateCountdownConsumed));
        if (days >= remaining) days -= remaining;
        PersonnelReturns.Schedule(world, PersonnelReturnContext.FromTask(task, person.Id), person.Id, task.Journey.DestinationPlaceId, home.Id, days,
            world.CurrentDateCountdownConsumed, events,
            new(origin, rules.Military.Place(home).Position, false), true,
            home.CorpsId);
    }
}
