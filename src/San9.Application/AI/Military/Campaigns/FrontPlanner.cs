using System.Collections.Immutable;
using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Offense;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed class FrontPlanner(CorpsForces forces, MilitaryOrders orders, BattlefieldAssessment battlefield,
    DefenseAssignments defenses)
{
    internal Dictionary<int, Post> Posts()
    {
        defenses.ReviewDefense();
        var homes = battlefield.Holdings.Homes;
        return homes.Count == forces.Places.Length ? homes :
            homes.Where(p => forces.Direct(p.Value.Place)).ToDictionary();
    }

    internal Situation Survey(AiCorpsState strategy)
    {
        var leader = forces.DecisionMaker;
        int caution = forces.Caution;
        int ambition = leader?.Ambition ?? 7;
        int judgment = leader is null ? 50 : forces.Ability(leader).Intelligence;
        if (forces.Force.AdviserId is int adviser && forces.GetOfficer(adviser) is { } staff && staff.OwnerId == forces.Owner)
            judgment = Math.Max(judgment, forces.Ability(staff).Intelligence);

        var posts = Posts();
        var ranked = CollectObjectives(posts, battlefield.Holdings, strategy.TargetSettlementId);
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
        ApplyPlayerPriorities(ranked);
        ranked.Sort((left, right) =>
        {
            int order = right.Directed.CompareTo(left.Directed);
            if (order == 0) order = right.Value.CompareTo(left.Value);
            return order != 0 ? order : left.Place.Id.CompareTo(right.Place.Id);
        });
        return new(posts, ranked);
    }

    private void ApplyPlayerPriorities(List<Objective> goals)
    {
        int bonus = PlayerAttack(forces.Companion.PlayerAttackBias).Bonus;
        bool exploit = forces.Companion.ExploitPlayerWars;
        if (bonus == 0 && !exploit) return;
        foreach (var group in goals.GroupBy(g => g.Place.OwnerId))
        {
            if (group.Key is not int owner || !forces.PlayerOpponent(owner)) continue;
            var sieges = exploit ? battlefield.ThirdPartySieges(owner) : null;
            foreach (var goal in group)
                goal.Value += bonus + (sieges is { Count: > 0 } && !sieges.Contains(goal.Place.Id) ? 15000 : 0);
        }
    }

    private List<Objective> CollectObjectives(Dictionary<int, Post> posts, Overview facts, int? directedId)
    {
        var fronts = new Dictionary<(int City, int? Owner), Front>();
        var goals = new Dictionary<int, Objective>();
        foreach (var post in posts.Values)
        {
            foreach (var target in forces.Objectives(post.Place, directedId))
            {
                bool directed = target.Id == directedId;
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
                        { Committed = deployed });
                }
                goal.Bases.Add(post);
            }
        }
        return goals.Values.ToList();
    }

    private long CityGain(SettlementState city, int ambition, int judgment)
    {
        long gain = 50000 + Math.Min(15000, city.DraftPopulation / 10L + (city.Commerce + (long)city.Cultivation) * 2);
        if (city.OwnerId is int enemy && forces.Geography.CityCount(enemy) == 1) gain += 18000 + 800 * ambition;
        int connections = 0;
        foreach (var next in forces.Nearby(city))
        {
            if (next.Id == city.Id || next.Kind != SettlementKind.City || next.OwnerId is not int neighbor) continue;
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
        if (forces.HarborStronghold(target, forces.Force)) gain += 5000;
        return gain;
    }
}
