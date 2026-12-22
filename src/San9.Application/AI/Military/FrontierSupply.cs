using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

// Optional stock for the next few turns. Never reserve these soldiers against
// an actual defense, a campaign or another post's immediate shortage.
internal sealed class FrontierSupply(CorpsForces forces, BattlefieldAssessment battlefield,
    MilitaryNavigation navigation, GarrisonIntel garrisons)
{
    private const int Horizon = 60;

    private sealed record Approach(SettlementState Enemy, SupplyPost Post, long Potential, uint Column);

    internal void Plan(IEnumerable<SupplyPost> posts, Func<SupplyPost, bool> canSupply)
    {
        if (forces.March is not { } march) return;
        var routes = Approaches(posts).ToArray();
        var candidates = new Dictionary<SupplyPost, List<long>>();
        foreach (var group in routes.GroupBy(a => a.Post))
        {
            var post = group.Key;
            if (!post.CanStage) continue;
            // A stocked front can donate without pathfinding if it keeps enough
            // even for simultaneous, unobstructed approaches.
            long upper = CombinedThreat(group.Select(a => a.Potential).ToList());
            if (upper <= post.ReadyMobile && post.Unreserved == 0) continue;
            post.MobileTarget = Math.Min(upper, garrisons.Commandable(post.Place, march).Wave);
            if (post.MobileTarget > post.ReadyMobile && post.Room > 0 && canSupply(post)) candidates.Add(post, []);
        }
        if (candidates.Count == 0) return;
        foreach (var group in routes.GroupBy(a => a.Enemy.Id))
        {
            if (!group.Any(a => candidates.ContainsKey(a.Post))) continue;
            var source = group.First();
            var enemy = source.Enemy;
            var travel = forces.Rules.Travel(march.Land, march.Naval, source.Column);
            var origin = forces.Rules.SettlementArea(enemy);
            var options = new List<(SupplyPost Post, int Weight)>();
            foreach (var route in group)
            {
                var post = route.Post;
                var city = post.Place;
                if (travel.OptimisticDays(origin, forces.Rules.SettlementArea(city)) > Horizon ||
                    navigation.OpenRoadDays(enemy.OwnerId!.Value, enemy, city, travel, Horizon) is not int days) continue;
                options.Add((post, Weight(days)));
            }
            if (options.Count == 0) continue;

            // Even a well-stocked city remains a possible target. Excluding it
            // would transfer the same army's full weight to the next city.
            long budget = source.Potential * options.Max(o => o.Weight) / 100;
            int total = options.Sum(o => o.Weight);
            foreach (var (post, weight) in options)
                if (candidates.TryGetValue(post, out var threats)) threats.Add(budget * weight / total);
        }

        foreach (var (post, threats) in candidates)
        {
            post.MobileTarget = Math.Min(post.MobileTarget, CombinedThreat(threats));
            post.Staging = Math.Clamp(post.MobileTarget - post.ReadyMobile, 0, ConvoySize);
        }
    }

    private IEnumerable<Approach> Approaches(IEnumerable<SupplyPost> posts)
    {
        int playerWeight = forces.Companion.PlayerFrontierStock switch
        {
            PlayerPressureLevel.Normal => 125,
            PlayerPressureLevel.Strong => 150,
            PlayerPressureLevel.Extreme => 200,
            _ => 100
        };
        foreach (var post in posts)
        {
            var home = post.Place;
            if (!post.Front || home.Kind != SettlementKind.City || forces.Geography.Sheltered(home.Id, forces.Owner)) continue;
            foreach (var enemy in Neighbors(home))
            {
                var (_, wave, column) = battlefield.Mobilization(enemy, 0);
                long potential = wave * Math.Min(AttackMorale, enemy.Morale) / AttackMorale;
                if (potential <= 0) continue;
                if (playerWeight != 100 && forces.PlayerOpponent(enemy.OwnerId)) potential = potential * playerWeight / 100;
                yield return new(enemy, post, potential, column);
            }
        }
    }

    private IEnumerable<SettlementState> Neighbors(SettlementState home) =>
        forces.Nearby(home).Concat(forces.Geography.NearbyCities(home.Id).Select(forces.GetSettlement).OfType<SettlementState>())
            .DistinctBy(s => s.Id).Where(s => s.OwnerId is int owner && owner != forces.Owner &&
                s.Soldiers > 0 && !forces.Geography.Sheltered(s.Id, owner));

    private static int Weight(int days) => days switch
    {
        <= 10 => 100, <= 20 => 85, <= 30 => 65, <= 40 => 45, <= 50 => 25, _ => 10
    };

    private static long CombinedThreat(List<long> sources)
    {
        if (sources.Count == 0) return 0;
        sources.Sort();
        long total = sources[^1];
        if (sources.Count > 1) total += sources[^2] / 2;
        for (int i = 0; i < sources.Count - 2; i++) total += sources[i] / 4;
        return total;
    }
}
