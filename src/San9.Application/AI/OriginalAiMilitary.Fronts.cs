using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // A front groups the approaches to one city district held by one opponent. A home may
    // serve several fronts. Its troops are never added to a pooled, freely spendable balance.
    private sealed class Front(int district)
    {
        internal int District => district;
        internal long Resistance;
    }

    private sealed class Objective(SettlementState place, Front front, bool directed, OriginalAiCampaign? previous)
    {
        internal SettlementState Place => place;
        internal Front Front => front;
        internal bool Directed => directed;
        internal OriginalAiCampaign? Previous => previous;
        internal readonly List<Post> Bases = [];
        internal long Value;
        internal long Committed;
        internal long Mobile;
    }

    private sealed record Situation(Dictionary<int, Post> Posts, List<Objective> Goals);

    private OfficerState? DecisionMaker => (Corps.IsRoot ? Force.LeaderId : Corps.LeaderId) is int id
        ? engine.GetOfficer(id) : null;
    private int Caution => Aggressive ? 0 : DecisionMaker?.Personality ?? 1;

    private Situation Survey(OriginalAiCorpsState strategy)
    {
        var leader = DecisionMaker;
        int caution = Caution;
        int ambition = leader?.Ambition ?? 7;
        int judgment = leader is null ? 50 : Ability(leader).Intelligence;
        if (Force.AdviserId is int adviser && engine.GetOfficer(adviser) is { } staff && staff.OwnerId == Owner)
            judgment = Math.Max(judgment, Ability(staff).Intelligence);

        ReviewDefense();
        var facts = Holdings;
        var posts = facts.Homes.Count == Places.Length ? facts.Homes :
            facts.Homes.Where(p => Direct(p.Value.Place)).ToDictionary();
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
            if (Coalition(target)) gain += 15000;
            if (goal.Committed > 0) gain += 12000;
            if (goal.Previous is { } old)
            {
                // Prefer finishing real progress. The value of an idle proposal fades
                // continuously; it cannot hold a front hostage to an obsolete plan.
                long elapsed = Math.Max(0, World.Clock.DayNumber - old.ProgressDay);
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
        var geography = Geography;
        var fronts = new Dictionary<(int City, int? Owner), Front>();
        var goals = new Dictionary<int, Objective>();
        foreach (var district in posts.Values.GroupBy(p => City(p.Place.Id)))
        {
            // Generate each crossing once per district. Military links and territorial
            // neighbors have different meanings, especially for ports and passes.
            var candidates = Related(district.Key).Concat(district.SelectMany(p => geography.Neighbors(p.Place.Id))
                .Select(p => engine.GetSettlement(p.Id)).OfType<SettlementState>()).DistinctBy(p => p.Id);
            foreach (var target in candidates)
            {
                if (!Target(target) || target.Facility?.BuilderUnitId is not null || !rules.TryPlace(target, out _)) continue;
                bool directed = target.Id == directedId;
                foreach (var post in district)
                {
                    if (!CanStage(post.Place, target, directed)) continue;
                    if (!goals.TryGetValue(target.Id, out var goal))
                    {
                        var key = (City(target.Id), target.OwnerId);
                        if (!fronts.TryGetValue(key, out var front)) fronts[key] = front = new(key.Item1);
                        long deployed = facts.Committed.GetValueOrDefault(target.Id);
                        long free = Math.Max(0, target.Soldiers - deployed);
                        front.Resistance += free;
                        var previous = Campaigns.IsEmpty ? null :
                            Campaigns.FirstOrDefault(c => c.ObjectiveId == target.Id && c.OpponentId == target.OwnerId);
                        goals.Add(target.Id, goal = new(target, front, directed, previous)
                            { Committed = deployed, Mobile = MobileThreat(target, facts, 20 + caution * 5) });
                    }
                    if (goal.Mobile > 0) post.Watch(target.Id, Counterattack(post.Place, goal));
                    goal.Bases.Add(post);
                }
            }
        }
        return goals.Values.ToList();
    }

    private long CityGain(SettlementState city, int ambition, int judgment)
    {
        long gain = 50000 + Math.Min(15000, city.DraftPopulation / 10L + (city.Commerce + (long)city.Cultivation) * 2);
        if (city.OwnerId is int enemy && Geography.CityCount(enemy) == 1) gain += 18000 + 800 * ambition;
        int connections = 0;
        foreach (int next in CityNeighbors.Neighbors(city.Id))
        {
            if (engine.GetSettlement(next)?.OwnerId is not int neighbor) continue;
            if (neighbor == Owner) connections++;
            else if (neighbor != city.OwnerId && StrategicOpponent(neighbor)) connections--;
        }
        return gain + connections * 3000L * judgment / 100;
    }

    private long FacilityGain(Objective goal)
    {
        var target = goal.Place;
        long gain = Fortified(target) ? 22000 : 12000;
        var approaches = Geography.Neighbors(target.Id).ToArray();
        if (goal.Bases.Any(b => City(b.Place.Id) == goal.Front.District) ||
            approaches.Any(p => p.OwnerId == Owner)) gain += 5000;
        // A link between separate holdings or across an enemy supply line.
        if (target.CanHostPersons && approaches.Any(a => a.OwnerId is not null &&
            (a.OwnerId == Owner || a.OwnerId == target.OwnerId) && approaches.Any(b => b.OwnerId == a.OwnerId &&
            a.CityId != b.CityId && !Geography.Borders(a.Id, b.Id)))) gain += 5000;
        if (HarborStronghold(target)) gain += 5000;
        return gain;
    }

    private long Counterattack(SettlementState home, Objective goal)
    {
        // An open forward post has no fortified reserve. A close enemy commander
        // can bring an entire team back before the departing army returns.
        if (Fortified(home) || goal.Place.OwnerId is not int owner ||
            !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march) ||
            !rules.ValidFormationPair(march, rules.BasicNavalFormationId)) return goal.Mobile;
        var force = World.Forces.First(f => f.Id == owner);
        long troops = Math.Min(goal.Place.Soldiers - 10000 - goal.Committed, Commandable(goal.Place, force, single: true));
        if (troops <= goal.Mobile || !rules.CanSelectFormation(force, march)) return goal.Mobile;
        var travel = rules.Travel(march, rules.BasicNavalFormationId, (uint)troops);
        return travel.OptimisticDays(rules.SettlementArea(goal.Place), rules.SettlementArea(home)) <= ResponseDays &&
            OpenRoadDays(owner, goal.Place, home, travel, ResponseDays) is not null ? troops : goal.Mobile;
    }

    private static AttackOrigin? Assign(AttackOrigin origin, Post post, int target)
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
