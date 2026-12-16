using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Military work owns route checks. Other work items only read its assignments.
    internal IReadOnlyList<OriginalAiDefensePriority> Defenses { get; private set; } = [];
    private bool defenseReviewed;

    private Post? GuardAt(SettlementState source, int? enemy = null, int? relieving = null, bool urgent = false)
    {
        ReviewDefense();
        var post = Holdings.Homes[source.Id];
        return post.Protected == 0 || enemy is int id && id == post.ThreatId ||
            post.Covers(relieving, urgent) ? null : post;
    }

    private OfficerState[] AvailableCommanders(int home, Post? guard) => guard?.CommanderId is int officer
        ? CommandersAt(home).Where(p => p.Id != officer).ToArray() : CommandersAt(home);

    // Both the main defensive priority and reserve checks on other fronts
    // use the same mobilizable garrison. A city with low morale can still
    // defend its own walls but cannot immediately exploit our departure.
    private long MobileThreat(SettlementState rival, Overview facts, int percent, long floor = 0)
    {
        if (rival.OwnerId is not int enemy || enemy == Owner || rival.Soldiers < 20000 ||
            rival.Morale < 90 || rival.ConfusionDaysRemaining > 0 || !CanReceive(rival) ||
            !Fortified(rival) || !StrategicOpponent(enemy)) return 0;
        long mobile = rival.Soldiers - 10000L - facts.Committed.GetValueOrDefault(rival.Id);
        long threat = mobile * percent / 100;
        if (threat <= floor) return 0;
        var force = World.Forces.First(f => f.Id == enemy);
        return Math.Min(threat, Commandable(rival, force));
    }

    private sealed record DefenseNeed(Post Post, int? Threat, long Shortage, bool Urgent, int Weight)
    {
        internal bool Attacked => Post.Threat > 0;
        internal readonly List<ReserveOption> Options = [];
    }

    private sealed record ReserveOption(Post Origin, int Commander, long Amount, long Value);

    private void ReviewDefense()
    {
        Refresh();
        if (defenseReviewed) return;
        defenseReviewed = true;
        Defenses = [];
        if (Force.IsBarbarian || Places.Length < 2) return;

        var needs = DefensiveNeeds().OrderByDescending(n => n.Urgent).ThenByDescending(n => n.Attacked)
            .ThenByDescending(n => n.Shortage * n.Weight).ThenBy(n => n.Post.Place.Id).ToArray();
        if (needs.Length == 0) return;
        foreach (var need in needs)
        {
            // A threatened post cannot also provide another post's mobile reserve.
            var focus = need.Post;
            focus.Protected = Math.Max(0, focus.Place.Soldiers - focus.Reserve);
            focus.ThreatId = need.Threat;
            focus.ProtectsUrgent = need.Urgent;
        }
        foreach (var need in needs) FindReserves(need);
        var assignments = new List<OriginalAiDefensePriority>(needs.Length);
        for (int i = 0; i < needs.Length; i++)
        {
            var need = needs[i];
            var best = AssignReserve(needs, i);
            if (best is not null)
            {
                var origin = best.Origin;
                origin.Protected = best.Amount;
                origin.ThreatId = need.Threat;
                origin.CommanderId = best.Commander;
                origin.Defends = need.Post.Place.Id;
                origin.ProtectsUrgent = need.Urgent;
            }
            assignments.Add(new(need.Post.Place.Id, need.Threat, need.Shortage, need.Attacked,
                best?.Origin.Place.Id, best?.Amount ?? 0, best?.Commander));
        }
        Defenses = assignments;
    }

    private IEnumerable<DefenseNeed> DefensiveNeeds()
    {
        var facts = Holdings;
        var geography = Geography;
        int percent = 30 + 10 * Caution;
        foreach (var place in Places)
        {
            var post = facts.Homes[place.Id];
            int? rival = null;
            bool urgent = false;
            long shortage;
            if (post.Threat > 0)
            {
                if (NeedAt(place) is not { } need) continue;
                shortage = need.Shortage;
                urgent = need.Urgent;
            }
            else
            {
                if (!Fortified(place) && !HarborStronghold(place) || place.Soldiers == 0 && post.Staff == 0) continue;
                long projected = 0;
                void Consider(int id)
                {
                    if (engine.GetSettlement(id) is not { } neighbor) return;
                    long threat = MobileThreat(neighbor, facts, percent, Math.Max(projected, place.Soldiers + post.Incoming));
                    if (threat <= projected) return;
                    projected = threat;
                    rival = id;
                }
                if (place.Kind == SettlementKind.City)
                    foreach (int city in CityNeighbors.Neighbors(place.Id)) Consider(city);
                foreach (var neighbor in geography.Neighbors(place.Id)) Consider(neighbor.Id);
                shortage = projected - place.Soldiers - post.Incoming;
            }
            if (shortage <= 0) continue;
            int weight = place.Kind == SettlementKind.City ?
                4 + CityNeighbors.Neighbors(place.Id).Count(id => engine.GetSettlement(id)?.OwnerId == Owner) : 2;
            yield return new(post, rival, shortage, urgent, weight);
        }
    }

    private void FindReserves(DefenseNeed need)
    {
        var target = need.Post.Place;
        int deadline = need.Urgent ? Forecast(target).ReliefDeadline : ResponseDays;
        foreach (var home in WorkSources)
        {
            var origin = Holdings.Homes[home.Id];
            if (origin == need.Post || origin.Threat > 0 || origin.Protected > 0 || home.ConfusionDaysRemaining > 0 ||
                home.Soldiers <= origin.Reserve || !Local(home.Id, target.Id) || IsAttackDestination(home.Id) ||
                People(home.Id).Length < 2) continue;
            var leader = CommandersAt(home.Id)[0];
            long amount = Math.Min(home.Soldiers - origin.Reserve, Math.Min(need.Shortage, Capacity(leader)));
            if (amount <= 0 || Basic([leader], true) is not { } pair) continue;
            int days;
            long delivered = amount;
            if (need.Attacked)
            {
                if (Fortified(home)) amount = Math.Min(ConvoySize, amount);
                if (ReliefRoute(home, target, leader, pair, (uint)amount, deadline) is not { } arrival) continue;
                (days, delivered) = arrival;
            }
            else
            {
                if (TravelEstimate(home, target, pair) > deadline ||
                    OpenRoadDays(Owner, home, target, rules.Travel(pair.Land, pair.Naval, (uint)amount), deadline) is not int eta)
                    continue;
                days = eta;
            }
            long value = TimelyStrength(delivered * need.Weight, days);
            need.Options.Add(new(origin, leader.Id, amount, value));
        }
    }

    // Compare just the alternatives that share a column. The opportunity cost
    // is the value lost by the other front if it must use its next-best donor.
    private static ReserveOption? AssignReserve(DefenseNeed[] needs, int index)
    {
        var here = needs[index];
        if (here.Options.Count == 0) return null;
        Dictionary<Post, long>? losses = null;
        for (int j = index + 1; j < needs.Length; j++)
        {
            var other = needs[j];
            if (other.Urgent != here.Urgent || other.Attacked != here.Attacked) break;
            ReserveOption? first = null;
            long second = 0;
            foreach (var choice in other.Options)
            {
                if (choice.Origin.Defends is not null) continue;
                if (first is null || choice.Value > first.Value)
                {
                    second = first?.Value ?? 0;
                    first = choice;
                }
                else second = Math.Max(second, choice.Value);
            }
            if (first is null || first.Value == second) continue;
            losses ??= [];
            losses[first.Origin] = Math.Max(losses.GetValueOrDefault(first.Origin), first.Value - second);
        }
        ReserveOption? best = null;
        long score = 0;
        foreach (var option in here.Options)
        {
            if (option.Origin.Defends is not null) continue;
            long net = option.Value - (losses?.GetValueOrDefault(option.Origin) ?? 0);
            if (net < score || net == score && best is not null) continue;
            best = option;
            score = net;
        }
        return best;
    }
}
