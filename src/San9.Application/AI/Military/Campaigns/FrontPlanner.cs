using System.Collections.Immutable;
using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class FrontPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, GarrisonIntel garrisons, DefenseAssignments defenses)
{
    internal Situation Survey(AiCorpsState strategy)
    {
        var leader = forces.DecisionMaker;
        int caution = forces.Caution;
        int ambition = leader?.Ambition ?? 7;
        int judgment = leader is null ? 50 : forces.Ability(leader).Intelligence;
        if (forces.Force.AdviserId is int adviser && forces.GetOfficer(adviser) is { } staff && staff.OwnerId == forces.Owner)
            judgment = Math.Max(judgment, forces.Ability(staff).Intelligence);

        defenses.ReviewDefense();
        var facts = battlefield.Holdings;
        var posts = facts.Homes.Count == forces.Places.Length ? facts.Homes :
            facts.Homes.Where(p => forces.Direct(p.Value.Place)).ToDictionary();
        foreach (var post in posts.Values)
        {
            post.Rival = null;
            post.Cover = post.OtherCover = 0;
        }
        var ranked = CollectObjectives(posts, facts, strategy.TargetSettlementId, caution);
        foreach (var goal in ranked)
        {
            var target = goal.Place;
            // Compare gains and costs on the same scale as deployable troops.
            long gain = target.Kind == SettlementKind.City ? CityGain(target, ambition, judgment) : FacilityGain(goal);
            if (target.OwnerId is int opponent && strategy.TargetForceId == opponent) gain += 15000;
            if (battlefield.Coalition(target)) gain += 15000;
            if (goal.Committed > 0) gain += 12000;
            if (goal.Previous is { } old)
            {
                // Prefer finishing real progress. The value of an idle proposal fades
                // continuously; it cannot hold a front hostage to an obsolete plan.
                long elapsed = Math.Max(0, forces.World.Clock.DayNumber - old.ProgressDay);
                gain += 16000 * ReinforcementWindow / (ReinforcementWindow + elapsed);
            }
            long flank = goal.Front.Resistance - Math.Max(0, target.Soldiers - goal.Committed);
            goal.Value = gain - target.Soldiers * (40L + caution * 10) / 100
                - Math.Min(gain / 2, flank * judgment / 500);
        }
        ranked.Sort((left, right) =>
        {
            int order = right.Directed.CompareTo(left.Directed);
            if (order == 0) order = right.Value.CompareTo(left.Value);
            return order != 0 ? order : left.Place.Id.CompareTo(right.Place.Id);
        });
        return new(posts, ranked);
    }

    private List<Objective> CollectObjectives(Dictionary<int, Post> posts, Overview facts, int? directedId, int caution)
    {
        var geography = forces.Geography;
        var fronts = new Dictionary<(int City, int? Owner), Front>();
        var goals = new Dictionary<int, Objective>();
        foreach (var district in posts.Values.GroupBy(p => forces.City(p.Place.Id)))
        {
            // Generate each crossing once per district. Military links and territorial
            // neighbors have different meanings, especially for ports and passes.
            var candidates = forces.Related(district.Key).Concat(district.SelectMany(p => geography.Neighbors(p.Place.Id))
                .Select(p => forces.GetSettlement(p.Id)).OfType<SettlementState>()).DistinctBy(p => p.Id);
            foreach (var target in candidates)
            {
                if (!forces.Target(target) || target.Facility?.BuilderUnitId is not null || !forces.Rules.TryPlace(target, out _)) continue;
                bool directed = target.Id == directedId;
                foreach (var post in district)
                {
                    if (!forces.CanStage(post.Place, target, directed)) continue;
                    if (!goals.TryGetValue(target.Id, out var goal))
                    {
                        var key = (forces.City(target.Id), target.OwnerId);
                        if (!fronts.TryGetValue(key, out var front)) fronts[key] = front = new(key.Item1);
                        long deployed = facts.Committed.GetValueOrDefault(target.Id);
                        long free = Math.Max(0, target.Soldiers - deployed);
                        front.Resistance += free;
                        var previous = orders.Campaigns.IsEmpty ? null :
                            orders.Campaigns.FirstOrDefault(c => c.ObjectiveId == target.Id && c.OpponentId == target.OwnerId);
                        goals.Add(target.Id, goal = new(target, front, directed, previous)
                            { Committed = deployed, Mobile = battlefield.MobileThreat(target, facts, 20 + caution * 5) });
                    }
                    if (goal.Mobile > 0) post.Watch(target.Id, CounterattackValue(post.Place, goal));
                    goal.Bases.Add(post);
                }
            }
        }
        return goals.Values.ToList();
    }

    private long CityGain(SettlementState city, int ambition, int judgment)
    {
        long gain = 50000 + Math.Min(15000, city.DraftPopulation / 10L + (city.Commerce + (long)city.Cultivation) * 2);
        if (city.OwnerId is int enemy && forces.Geography.CityCount(enemy) == 1) gain += 18000 + 800 * ambition;
        int connections = 0;
        foreach (int next in forces.CityNeighbors.Neighbors(city.Id))
        {
            if (forces.GetSettlement(next)?.OwnerId is not int neighbor) continue;
            if (neighbor == forces.Owner) connections++;
            else if (neighbor != city.OwnerId && forces.StrategicOpponent(neighbor)) connections--;
        }
        return gain + connections * 3000L * judgment / 100;
    }

    private long FacilityGain(Objective goal)
    {
        var target = goal.Place;
        long gain = forces.Fortified(target) ? 22000 : 12000;
        var approaches = forces.Geography.Neighbors(target.Id).ToArray();
        if (goal.Bases.Any(b => forces.City(b.Place.Id) == goal.Front.District) ||
            approaches.Any(p => p.OwnerId == forces.Owner)) gain += 5000;
        // A link between separate holdings or across an enemy supply line.
        if (target.CanHostPersons && approaches.Any(a => a.OwnerId is not null &&
            (a.OwnerId == forces.Owner || a.OwnerId == target.OwnerId) && approaches.Any(b => b.OwnerId == a.OwnerId &&
            a.CityId != b.CityId && !forces.Geography.Borders(a.Id, b.Id)))) gain += 5000;
        if (defenses.HarborStronghold(target)) gain += 5000;
        return gain;
    }

    private long CounterattackValue(SettlementState home, Objective goal)
    {
        // An open forward post has no fortified reserve. A close enemy commander
        // can bring an entire team back before the departing army returns.
        if (forces.Fortified(home) || goal.Place.OwnerId is not int owner ||
            !forces.Policy.Formations.TryGetValue(AiFormationRole.March, out int march) ||
            !forces.Rules.ValidFormationPair(march, forces.Rules.BasicNavalFormationId)) return goal.Mobile;
        var force = forces.World.Forces.First(f => f.Id == owner);
        long troops = Math.Min(goal.Place.Soldiers - 10000 - goal.Committed, garrisons.Commandable(goal.Place, force, single: true));
        if (troops <= goal.Mobile || !forces.Rules.CanSelectFormation(force, march)) return goal.Mobile;
        var travel = forces.Rules.Travel(march, forces.Rules.BasicNavalFormationId, (uint)troops);
        return travel.OptimisticDays(forces.Rules.SettlementArea(goal.Place), forces.Rules.SettlementArea(home)) <= ResponseDays &&
            navigation.OpenRoadDays(owner, goal.Place, home, travel, ResponseDays) is not null ? troops : goal.Mobile;
    }

    internal static AttackOrigin? Assign(AttackOrigin origin, Post post, int target)
    {
        if (post.CommanderId is not null && post.ThreatId != target)
        {
            if (origin.Spare is not { } spare) return null;
            origin = spare;
        }
        return WithReserve(origin, post.Hold(target));
    }

    private static AttackOrigin? WithReserve(AttackOrigin origin, long hold)
    {
        if (hold <= origin.Reserve) return origin;
        long available = Math.Min(origin.Potential, origin.Place.Soldiers - hold);
        return available < MinimumAttack(origin.Place) ? null : origin with { Reserve = hold, Potential = available };
    }
}
