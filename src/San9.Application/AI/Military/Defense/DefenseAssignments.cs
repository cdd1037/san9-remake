using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Defense;

internal sealed class DefenseAssignments(CorpsForces forces, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges,
    FormationPlanner formations)
{
    private bool defenseReviewed;

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Holdings) defenseReviewed = false;
    }

    // Military work owns route checks. Other work items only read its assignments.
    internal IReadOnlyList<DefensePriority> Priorities { get; private set; } = [];

    internal Post? GuardAt(SettlementState source, int? relieving = null, bool urgent = false)
    {
        ReviewDefense();
        var post = battlefield.Holdings.Homes[source.Id];
        return post.Protected == 0 || post.Covers(relieving, urgent) ? null : post;
    }

    internal OfficerState[] AvailableCommanders(int home, Post? guard) => guard?.CommanderId is int officer
        ? forces.CommandersAt(home).Where(p => p.Id != officer).ToArray() : forces.CommandersAt(home);

    private sealed record DefenseNeed(Post Post, int? Threat, long Shortage, bool Urgent, int Weight)
    {
        internal bool Attacked => Post.Threat > 0;
        internal readonly List<ReserveOption> Options = [];
    }

    private sealed record ReserveOption(Post Origin, int Commander, long Amount, long Value);

    internal void ReviewDefense()
    {
        if (defenseReviewed) return;
        defenseReviewed = true;
        Priorities = [];
        // A lone post still guards its flanks on departure. There is no other
        // post to protect, so it needs no cross-post assignments.
        if (forces.Force.IsBarbarian || forces.Places.Length < 2) return;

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
        var assignments = new List<DefensePriority>(needs.Length);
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
        Priorities = assignments;
    }

    private IEnumerable<DefenseNeed> DefensiveNeeds()
    {
        var facts = battlefield.Holdings;
        foreach (var post in facts.Homes.Values)
        {
            var place = post.Place;
            if (!forces.Direct(place)) continue;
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
                if (!forces.Fortified(place) && !HarborStronghold(place) || place.Soldiers == 0 && post.Staff == 0) continue;
                var flank = post.Exposure;
                if (flank.Strongest <= place.Soldiers) continue;
                rival = flank.Rival;
                shortage = flank.Strongest - place.Soldiers;
                if (post.Incoming > 0) shortage -= battlefield.TimelyIncoming(place.Id, ResponseDays);
            }
            if (shortage <= 0) continue;
            int weight = place.Kind == SettlementKind.City ?
                4 + forces.Nearby(place).Count(s => s.Id != place.Id && s.Kind == SettlementKind.City && s.OwnerId == forces.Owner) : 2;
            yield return new(post, rival, shortage, urgent, weight);
        }
    }

    private void FindReserves(DefenseNeed need)
    {
        var target = need.Post.Place;
        int deadline = need.Post.Relief?.Deadline ?? ResponseDays;
        foreach (var home in forces.WorkSources)
        {
            var origin = battlefield.Holdings.Homes[home.Id];
            if (origin == need.Post || origin.Threat > 0 || origin.Protected > 0 || home.ConfusionDaysRemaining > 0 ||
                home.Soldiers <= origin.Reserve || battlefield.IsAttackDestination(home.Id) ||
                forces.People(home.Id).Length < 2) continue;
            var leader = forces.CommandersAt(home.Id)[0];
            long amount = Math.Min(home.Soldiers - origin.LocalGuard, Math.Min(need.Shortage, forces.Capacity(leader)));
            if (amount <= 0 || formations.Basic([leader], true) is not { } pair) continue;
            int days;
            long delivered = amount;
            if (need.Attacked)
            {
                if (forces.Fortified(home)) amount = Math.Min(ConvoySize, amount);
                if (ReliefRoute(home, target, leader, pair, (uint)amount, deadline) is not { } arrival) continue;
                (days, delivered) = arrival;
            }
            else
            {
                if (navigation.TravelEstimate(home, target, pair) > deadline ||
                    navigation.OpenRoadDays(forces.Owner, home, target, forces.Rules.Travel(pair.Land, pair.Naval, (uint)amount), deadline) is not int eta)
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

    internal bool HarborStronghold(SettlementState place) => place.Kind == SettlementKind.Facility &&
        forces.Policy.HarborReliefTacticId is int tactic && forces.Force.ProvidedTactics.Contains(tactic) &&
        forces.Rules.TryPlace(place, out var p) && p.FacilityTypeId is int type && forces.Rules.Facilities[type].IsHarbor;

    internal ReliefNeed? NeedAt(SettlementState place) =>
        forces.Fortified(place) || HarborStronghold(place) ? ReliefShortageAt(place) : null;

    // Convoys can also serve outposts that do not qualify for a defensive sortie.
    internal ReliefNeed? ReliefShortageAt(SettlementState place)
    {
        var attackers = battlefield.Pressure(place.Id);
        if (attackers.Length == 0 || battlefield.Holdings.Homes[place.Id].Threat <= place.Soldiers || sieges.Withdrawing(place)) return null;
        var post = battlefield.Holdings.Homes[place.Id];
        if (!post.ReliefChecked)
        {
            post.Relief = AssessRelief(place, attackers, post.Room);
            post.ReliefChecked = true;
        }
        return post.Relief;
    }

    private ReliefNeed? AssessRelief(SettlementState place, UnitState[] attackers, long space)
    {
        var risk = sieges.Forecast(place);
        if (risk.Total <= place.Soldiers) return null;
        if (risk.Incoming > place.Soldiers)
        {
            long shortage = risk.Incoming - battlefield.ReliefDefense(place, risk.ReliefDeadline, attackers,
                Math.Max(0, risk.Incoming - sieges.GarrisonFloor(place, risk.Exposure)));
            if (shortage > 0) return new(place, shortage, space, true, risk.ReliefDeadline);
        }
        long gap = risk.Total - battlefield.ReliefDefense(place, ResponseDays, attackers);
        return gap > 0 ? new(place, gap, space, false, ResponseDays) : null;
    }

    internal sealed record ReliefColumn(SettlementState Place, OfficerState Leader, uint Amount,
        int Days, long Delivered, bool Emergency)
    {
        internal long Cost(int deadline) => Days + (Amount - Delivered) * deadline / Amount;
    }

    // An evacuation must not count a rescue the same corps would be unable to launch.
    internal IEnumerable<ReliefColumn> Reinforcements(ReliefNeed need)
    {
        ReviewDefense();
        var options = new List<ReliefColumn>();
        foreach (var source in forces.Places)
        {
            if (source.Id == need.Place.Id || source.ConfusionDaysRemaining > 0 || source.Soldiers <= 1000 ||
                forces.People(source.Id).Length == 0 || sieges.Withdrawing(source)) continue;
            var post = battlefield.Holdings.Homes[source.Id];
            var guard = GuardAt(source, relieving: need.Place.Id, urgent: need.Urgent);
            long usable = source.Soldiers - (guard?.Hold() ?? post.LocalGuard);
            bool emergency = usable <= 0;
            bool fortified = forces.Fortified(source);
            if (emergency)
            {
                // Lend the last reserve only from a safe pass to its adjacent threatened city.
                if (!fortified || source.Kind == SettlementKind.City || !need.Urgent ||
                    need.Place.Kind != SettlementKind.City || post.Threat != 0 || guard is not null ||
                    battlefield.IsAttackDestination(source.Id) || !forces.CanStartSettlementWork(source.Id) ||
                    forces.City(source.Id) != forces.City(need.Place.Id) && !forces.Geography.Borders(source.Id, need.Place.Id)) continue;
                usable = source.Soldiers;
            }
            var officers = AvailableCommanders(source.Id, guard);
            if (officers.Length == 0 || guard?.CommanderId is not null && officers.Length < 2) continue;
            var leader = officers[0];
            long maximum = fortified ? Math.Min(ConvoySize, forces.Capacity(leader)) : forces.Capacity(leader);
            uint amount = (uint)Math.Min(Math.Min(usable, maximum), Math.Min(need.Space, need.Shortage));
            if (amount == 0 || formations.Basic([leader], true) is not { } pair ||
                ReliefRoute(source, need.Place, leader, pair, amount, need.Deadline) is not { } arrival) continue;
            options.Add(new(source, leader, amount, arrival.Days, arrival.Delivered, emergency));
        }
        return options.OrderBy(o => o.Emergency)
            .ThenByDescending(o => battlefield.Holdings.Homes[o.Place.Id].Defends == need.Place.Id)
            .ThenBy(o => o.Cost(need.Deadline)).ThenBy(o => o.Days).ThenByDescending(o => o.Amount);
    }

    private (int Days, long Delivered)? ReliefRoute(SettlementState source, SettlementState target, OfficerState leader,
        (int Land, int? Naval) pair, uint amount, int deadline)
    {
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, target.Id);
        if (navigation.TravelEstimate(source, target, pair) > deadline ||
            navigation.RouteFrom(source, pair.Land, pair.Naval, order, forces.Policies(true), amount) is not
                { Obstacle: false, HostileBuilding: false } route || route.Days > deadline) return null;
        long delivered = risks.AssessMarch(source, target.Id, route, pair.Land, pair.Naval, amount,
            forces.Ability(leader).Leadership, entering: true)?.Delivery(amount) ?? amount;
        return delivered > 0 ? (route.Days, delivered) : null;
    }
}
