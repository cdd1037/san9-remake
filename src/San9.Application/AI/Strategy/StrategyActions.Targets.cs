using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Strategy;

internal sealed partial class StrategyActions
{
    private IEnumerable<Target> Targets(AiWork work, AiState state, int? opponent)
    {
        int owner = Owner;
        var forces = World.Forces.Where(f => !f.IsDormant && !f.IsEliminated && f.Id != owner).ToArray();
        int Rank(int id) => state.DiplomaticOrder.Contains(id) ? state.DiplomaticOrder.Length - state.DiplomaticOrder.IndexOf(id) : 0;
        bool Serving(int id) => World.Officers.Count(p => p.OwnerId == id && !p.IsDormant && p.IsServing) >= 2;
        bool Normal(SettlementState s) => !s.IsDormant && !s.IsDestroyed && s.Durability > 0 &&
            s.Facility?.BuilderUnitId is null && s.OwnerId == opponent &&
            (military is null || !military.TryPlace(s, out var place) || place.FacilityTypeId is not int type ||
                !content.AiPolicy.Military.RouteObstacleFacilityIds.Contains(type));
        bool Adjacent(int first, int second) => Geography.Places.Where(p => p.OwnerId == first)
            .Any(p => Geography.Neighbors(p.Id).Any(n => n.OwnerId == second));
        bool FriendlyFieldUnit(UnitState u) => u.OwnerId == Owner && !u.IsPersonnel && !u.IsEmbedded &&
            u.FormationId is not null && u.HasEnteredDailyCycle;
        MilitaryEngagementSnapshot? engagements = null;
        bool Engaged(UnitState unit) => military is not null &&
            (engagements ??= MilitaryEngagementQuery.Capture(World, military)).Units.Contains(unit.Id);
        switch (work)
        {
            case AiWork.FalseReport:
            case AiWork.Confuse:
                return World.Units.Where(u => !u.IsPersonnel && !u.IsEmbedded && u.FormationId is not null && u.OwnerId != Owner &&
                        u.HasEnteredDailyCycle && u.Soldiers >= 5000 && u.Condition is not (UnitCondition.Disguised or UnitCondition.NoFormation or UnitCondition.Routed or UnitCondition.HighSpirits) &&
                        Threatens(u, work == AiWork.FalseReport) &&
                        HasFriendlyUnitTarget(u.Id, work == AiWork.FalseReport) == (work == AiWork.Confuse))
                    .OrderBy(u => World.Officers.Where(p => p.UnitId == u.Id && p.IsServing).Select(p =>
                        work == AiWork.FalseReport ? Ability(p).Intelligence : Ability(p).Leadership).DefaultIfEmpty(0).Max())
                    .Select(u => new Target(u.Id)).ToArray();
            case AiWork.Encourage:
                return World.Units.Where(u => FriendlyFieldUnit(u) && u.Condition != UnitCondition.HighSpirits &&
                        u.Morale <= 80 && Engaged(u))
                    .OrderBy(u => u.Morale).Select(u => new Target(u.Id)).ToArray();
            case AiWork.Reinforce:
                if (military is not { } reliefRules) return [];
                bool ReliefMission(UnitState unit) => (unit.HasForcedReturn ? MilitaryOrderKind.Return : unit.Order?.Kind) switch
                {
                    MilitaryOrderKind.Transport => false,
                    MilitaryOrderKind.Return or MilitaryOrderKind.Construct => Engaged(unit),
                    _ => true,
                };
                return World.Units.Where(u => FriendlyFieldUnit(u) && u.Morale >= 25 && ReliefMission(u) &&
                        UnitSoldierCapacity.Remaining(u.Soldiers, UnitSoldierCapacity.Read(World, u, governance, reliefRules)) >= 3000)
                    .OrderBy(u => u.Soldiers).Select(u => new Target(u.Id)).ToArray();
            case AiWork.Alienate:
                var dispatched = World.Simulation.Tasks.Where(t => t.ForceId == owner && t.Kind == "strategy-alienate")
                    .Select(t => t.Journey?.TargetOfficerId).ToHashSet();
                var targets = World.Officers.Where(p => p.OwnerId == opponent && p.IsVisible && p.IsServing &&
                    p.Status != OfficerStatus.Ruler && !p.IsDormant && !dispatched.Contains(p.Id) &&
                    p.Loyalty >= 70 && Ability(p).Intelligence <= 90 && Best(p) >= 60).Select(p => new Target(p.Id)).ToArray();
                // Remove record-order bias before the existing first-feasible-target selection.
                for (int i = targets.Length - 1; i > 0; i--)
                {
                    int selected = random.Next(i + 1);
                    (targets[i], targets[selected]) = (targets[selected], targets[i]);
                }
                return targets;
            case AiWork.Burn:
            case AiWork.Seize:
                if (forces.FirstOrDefault(f => f.Id == opponent)?.IsBarbarian != false) return [];
                // Work 31 checks the opponent first. Mission eligibility checks each target's own corps.
                if (work == AiWork.Seize && !World.Corps.Any(c => c.OwnerId == opponent && c.IsRoot && c.Treasury.Money > 0)) return [];
                var buildings = World.Settlements.Where(s => Normal(s) && CommanderLeadership(s) <= 90 &&
                    (work != AiWork.Burn || s.Durability >= 50));
                return (work == AiWork.Burn ? buildings.OrderByDescending(s => s.Durability) :
                    buildings.OrderBy(CommanderLeadership)).Select(s => new Target(s.Id)).ToArray();
            case AiWork.Gossip:
                if (opponent is not int first || !Serving(first)) return [];
                bool PendingGossip(int otherId) => World.Simulation.Tasks.Any(t =>
                    t.ForceId == owner && t.Journey?.Gossip is { } mission &&
                    (mission.FirstTargetForceId == first && mission.SecondTargetForceId == otherId ||
                     mission.FirstTargetForceId == otherId && mission.SecondTargetForceId == first));
                int? second = forces.Where(f => f.Id != first && !f.IsBarbarian && Adjacent(first, f.Id) &&
                        Relation(first, f.Id) > 0 && !PendingGossip(f.Id))
                    .OrderBy(f => Relation(first, f.Id)).Select(f => (int?)f.Id).FirstOrDefault();
                if (second is not int other) return [];
                return StrategyPlanner.IsOpponent(World, Owner, other) && Serving(other)
                    ? [new(first, other), new(other, first)] : [new(first, other)];
            case AiWork.Gift:
                var alliance = World.Simulation.Alliance;
                if (World.Forces.Single(f => f.Id == Owner).IsBarbarian || alliance?.TargetForceId == Owner) return [];
                var front = Fighting(state);
                return forces.Where(f => !f.IsBarbarian && Adjacent(Owner, f.Id) &&
                        alliance?.TargetForceId != f.Id && !front.Outgoing.Contains(f.Id) &&
                        state.CanVisit(work, Owner, f.Id, World.Clock) && !NegotiatingPeace(f.Id) &&
                        (alliance?.LeaderForceId == f.Id && alliance.MemberForceIds.Contains(Owner) ||
                            Relation(Owner, f.Id) is >= 20 and < 60))
                    .Select(f => (f.Id, Priority: GiftPriority(f.Id, front)))
                    .Where(p => p.Priority > 0).OrderByDescending(p => p.Priority).ThenByDescending(p => Rank(p.Id))
                    .Select(p => new Target(p.Id)).ToArray();
            case AiWork.Surrender:
                return forces.Where(f => !f.IsBarbarian && Adjacent(Owner, f.Id) && Rank(f.Id) < Rank(Owner) && Relation(Owner, f.Id) < 40 &&
                        state.CanVisit(work, Owner, f.Id, World.Clock) && !NegotiatingPeace(f.Id))
                    .OrderBy(f => Rank(f.Id)).Select(f => new Target(f.Id)).ToArray();
            case AiWork.ReturnPrisoner:
                int requester = Owner;
                var pending = World.Simulation.Tasks.Where(t => t.PrisonerReturn is not null && t.ForceId == requester)
                    .Select(t => t.PrisonerReturn!.PrisonerId).ToHashSet();
                var captives = World.Officers.Where(p => !p.IsDormant && p.Status == OfficerStatus.Captive &&
                    p.OwnerId == requester && !pending.Contains(p.Id));
                return forces.Join(captives, f => (int?)f.Id, Holder, (f, p) => (Person: p, Holder: f.Id))
                    .OrderByDescending(p => 460L * Best(p.Person) + Sum(p.Person)).Select(p => new Target(p.Person.Id, p.Holder)).ToArray();
            case AiWork.RequestAttack:
                if (opponent is not int attack) return [];
                return forces.Where(f => !f.IsBarbarian && f.Id != attack && Relation(Owner, f.Id) >= 40 &&
                        StrategyPlanner.IsOpponent(World, f.Id, attack) && state.CanVisit(work, Owner, f.Id, World.Clock) &&
                        !World.Simulation.Tasks.Any(t => t.AttackRequest?.TargetForceId == f.Id) &&
                        !World.Simulation.AttackRequests.Any(r => r.Connects(Owner, f.Id) || r.RequestedForceId == f.Id) &&
                        World.Corps.Where(c => c.OwnerId == f.Id && c.IsRoot).Any(c => c.Treasury.Food >= 2000))
                    .OrderByDescending(f => Relation(f.Id, Owner) - Relation(f.Id, attack))
                    .SelectMany(f => World.Settlements.Where(s => Normal(s) && BuildingPriority(s) > 0 && s.OwnerId == attack && s.Soldiers >= 10000 &&
                            Geography.Neighbors(s.Id).Any(n => n.OwnerId == f.Id) &&
                            !AlreadyAttacking(f.Id, s.Id) && engine.CanProposeAttackRequest(Owner, f.Id, s.Id))
                        .OrderByDescending(BuildingPriority).Select(s => new Target(f.Id, s.Id))).ToArray();
            default: throw new ArgumentOutOfRangeException(nameof(work));
        }
    }

    private int CommanderLeadership(SettlementState place)
    {
        var commander = World.Officers.FirstOrDefault(p => p.IsCommander && p.IsServing && !p.IsDormant &&
            p.OwnerId == place.OwnerId && p.SettlementId == place.Id && p.UnitId is null);
        return commander is null ? 0 : Ability(commander).Leadership;
    }
    private int? Holder(OfficerState p) => p.UnitId is int unit ? World.Units.FirstOrDefault(u => u.Id == unit)?.OwnerId :
        World.Settlements.FirstOrDefault(s => s.Id == p.SettlementId)?.OwnerId;
    private bool HasFriendlyUnitTarget(int targetId, bool falseReport) =>
        World.Units.Any(own => own.OwnerId == Owner && !own.IsPersonnel &&
            (falseReport ? Direct(own) : !own.IsEmbedded) && own.EffectiveOrder?.UnitId == targetId);
    private bool Threatens(UnitState unit, bool direct)
    {
        var order = unit.EffectiveOrder;
        if (order?.UnitId is int id)
        {
            var target = World.Units.FirstOrDefault(u => u.Id == id);
            return target is null || (direct ? Direct(target) : target.OwnerId == Owner);
        }
        if (order?.SettlementId is int home)
        {
            var target = World.Settlements.FirstOrDefault(s => s.Id == home);
            return target is null || (direct ? Direct(target) : target.OwnerId == Owner);
        }
        return false;
    }
    private int BuildingPriority(SettlementState s)
    {
        if (s.Kind == SettlementKind.City) return 7;
        // Facility roles are authored; executable category numbers do not enter the planner.
        if (military is not null && military.TryPlace(s, out var p) && p.FacilityTypeId is int type)
            return content.AiPolicy.DiplomacyFacilityPriorities.GetValueOrDefault(type);
        return 0;
    }
    private bool Spatial(AiWork work, OfficerState actor, Target target, AiWorkRule rule)
    {
        if (work == AiWork.Alienate || work is AiWork.Gift or AiWork.ReturnPrisoner or AiWork.Surrender) return true;
        if (work == AiWork.RequestAttack)
            return InRange(actor, RulerPosition(target.Id), rule);
        if (work == AiWork.Gossip) return true;
        int? region = work is AiWork.Burn or AiWork.Seize ? target.Id :
            World.Units.FirstOrDefault(u => u.Id == target.Id) is { } unit ? military?.RegionAt(unit.Position) : null;
        return region is int home && Near(actor.SettlementId!.Value, home);
    }
    private bool SourceInRange(AiWork work, OfficerState actor, Target target, AiWorkRule rule)
    {
        if (work is AiWork.Gift or AiWork.ReturnPrisoner or AiWork.Surrender or AiWork.Alienate) return true;
        if (work == AiWork.Gossip)
            return InRange(actor, RulerPosition(target.Id), rule) || InRange(actor, RulerPosition(target.Second!.Value), rule);
        if (work == AiWork.RequestAttack)
            return InRange(actor, RulerPosition(target.Id), rule);
        var position = work is AiWork.Burn or AiWork.Seize ? PlacePosition(target.Id) :
            World.Units.FirstOrDefault(u => u.Id == target.Id)?.Position;
        return InRange(actor, position, rule);
    }
    private bool ReliefSourceReady(OfficerState actor, CampaignCommitments commitments)
    {
        var source = World.Settlements.Single(s => s.Id == actor.SettlementId);
        return commitments.Available(source) >= Math.Max(6000, ReliefBaseReserve(source) + 3000);
    }

    // Available actors for these missions come from cities, so no facility-role branch is needed.
    private long ReliefBaseReserve(SettlementState source) => Geography.Priority(source.Id, Owner) ? 10000 : 0;

    private bool RetainsRelief(OfficerState actor, CampaignCommitments commitments)
    {
        if (military is null) return false;
        var source = World.Settlements.Single(s => s.Id == actor.SettlementId);
        int count = 0;
        foreach (var unit in World.Units.Where(u => !u.IsPersonnel && !u.IsEmbedded && u.FormationId is not null &&
                     u.HasEnteredDailyCycle && u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised or UnitCondition.NoFormation) &&
                     u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } o && o.SettlementId == source.Id))
        {
            if (PlacePosition(source.Id) is not { } from) continue;
            var travel = military.Travel(unit);
            pathQueries++;
            var approach = terrainRoutes.FindRouteIntoRange(travel.Map, unit.Position, military.SettlementArea(source), travel.Shape, travel.Mode);
            if (!approach.Reachable || approach.Cost >= 5L * travel.DailyBudget) continue;
            pathQueries++;
            var route = terrainRoutes.FindRouteIntoRange(travel.Map, from, new MapOccupancy(unit.Position, military.UnitFootprint(unit)), travel.Shape, travel.Mode);
            if (!route.Reachable) continue;
            bool excluded = false;
            foreach (var point in route.Steps)
            {
                var building = World.Settlements.FirstOrDefault(s => s.Id != source.Id && !s.IsDestroyed &&
                    military.SettlementArea(s).Overlaps(new(point, new(1, 1))));
                if (building is null) continue;
                if (military.TryPlace(building, out var place) && place.FacilityTypeId is int type &&
                    content.AiPolicy.Military.RouteObstacleFacilityIds.Contains(type) ||
                    building.OwnerId is int owner && StrategyPlanner.IsOpponent(World, unit.OwnerId, owner)) { excluded = true; break; }
            }
            if (!excluded) count++;
        }
        return commitments.Available(source) >= Math.Max(ReliefBaseReserve(source), 8000L + Math.Min(20000L, 4000L * count)) + 3000;
    }
}
