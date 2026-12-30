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
        internal bool SingleRival => Threat.HasValue && Post.Exposure.Second <= Post.Place.Soldiers;
        internal int? SharedBase;
        internal readonly Dictionary<Post, ReserveOption> Options = [];
    }

    private sealed record ReserveOption(Post Origin, int Commander, long Amount, long Value)
    {
        internal List<DefenseNeed>? Alternatives;
        internal long Loss;
        // Prefer shared coverage only when it preserves the best response elsewhere.
        internal (int Covered, long Net) Score => (Loss == 0 ? Alternatives?.Count ?? 0 : 0, Value - Loss);
    }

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
            // The primary entry already accounts for the entire shared column.
            var best = need.SharedBase.HasValue ? null : AssignReserve(needs, i);
            if (best is not null)
            {
                var origin = best.Origin;
                origin.Protected = best.Amount;
                origin.ThreatId = need.Threat;
                origin.CommanderId = best.Commander;
                origin.Defends = need.Post.Place.Id;
                origin.SharedReserve = best.Alternatives is not null;
                origin.ProtectsUrgent = need.Urgent;
            }
            assignments.Add(new(need.Post.Place.Id, need.Threat, need.Shortage, need.Attacked,
                need.SharedBase ?? best?.Origin.Place.Id, best?.Amount ?? 0, best?.Commander));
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
                if (!forces.CanReinforce(place, forces.Force) || place.Soldiers == 0 && post.Staff == 0) continue;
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
        long limit = Math.Min(need.Shortage, need.Post.Room);
        if (limit <= 0 || forces.March is not { } pair) return;
        foreach (var home in forces.WorkSources)
        {
            var origin = battlefield.Holdings.Homes[home.Id];
            if (origin == need.Post || origin.Threat > 0 || origin.Protected > 0 || home.ConfusionDaysRemaining > 0 ||
                home.Soldiers <= origin.Reserve || battlefield.IsAttackDestination(home.Id) ||
                forces.People(home.Id).Length < 2) continue;
            var leader = forces.CommandersAt(home.Id)[0];
            long amount = Math.Min(home.Soldiers - origin.LocalGuard, limit);
            if (amount <= 0) continue;
            int days;
            long delivered;
            if (need.Post.Relief is { } relief)
            {
                if (ReliefFrom(home, relief, leader, amount) is not { } column) continue;
                (days, delivered, amount) = (column.Days, column.Delivered, column.March.Soldiers);
            }
            else
            {
                amount = Math.Min(amount, formations.MarchCapacity([leader], pair, forces.Corps.Treasury.Money));
                if (amount == 0 || navigation.TravelEstimate(home, target, pair) > ResponseDays ||
                    navigation.OpenRoadDays(forces.Owner, home, target, forces.Rules.Travel(pair.Land, pair.Naval, (uint)amount),
                        ResponseDays) is not int eta) continue;
                days = eta;
                delivered = amount;
            }
            long value = TimelyStrength(delivered * need.Weight, days);
            need.Options.Add(origin, new(origin, leader.Id, amount, value));
        }
    }

    // Each option has already passed the road, capacity and deadline checks
    // for its own destination. Only a complete response can be interchangeable.
    private static bool ShareOption(DefenseNeed here, DefenseNeed other, ReserveOption choice)
    {
        if (choice.Amount != other.Shortage || choice.Origin.Place.Kind != SettlementKind.City ||
            !here.Options.TryGetValue(choice.Origin, out var common) || common.Commander != choice.Commander ||
            common.Amount != here.Shortage || choice.Origin.Frontier) return false;
        (common.Alternatives ??= []).Add(other);
        return true;
    }

    // Compare just the alternatives that share a column. The opportunity cost
    // is the value lost by the other front if it must use its next-best donor.
    private static ReserveOption? AssignReserve(DefenseNeed[] needs, int index)
    {
        var here = needs[index];
        if (here.Options.Count == 0) return null;
        for (int j = index + 1; j < needs.Length; j++)
        {
            var other = needs[j];
            if (other.Urgent != here.Urgent || other.Attacked != here.Attacked) break;
            if (other.SharedBase.HasValue) continue;
            bool sameRival = here.Threat == other.Threat && here.SingleRival && other.SingleRival;
            ReserveOption? first = null;
            bool firstShared = false;
            long second = 0;
            foreach (var choice in other.Options.Values)
            {
                if (choice.Origin.Defends is not null) continue;
                bool shared = sameRival && ShareOption(here, other, choice);
                if (first is null || choice.Value > first.Value)
                {
                    second = first?.Value ?? 0;
                    first = choice;
                    firstShared = shared;
                }
                else second = Math.Max(second, choice.Value);
            }
            if (first is not null && !firstShared && here.Options.TryGetValue(first.Origin, out var option))
                option.Loss = Math.Max(option.Loss, first.Value - second);
        }
        var best = here.Options.Values.Where(o => o.Origin.Defends is null && o.Value >= o.Loss)
            .MaxBy(o => o.Score);
        if (best?.Alternatives is { } alternatives)
        {
            foreach (var other in alternatives) other.SharedBase = best.Origin.Place.Id;
            return best with { Amount = Math.Max(best.Amount, alternatives.Max(n => n.Shortage)) };
        }
        return best;
    }

    internal ReliefNeed? NeedAt(SettlementState place) =>
        forces.CanReinforce(place, forces.Force) ? ReliefShortageAt(place) : null;

    // Keep this turn's shortage even when a slower column is already on the road.
    // Only extend the search if another late arrival would still help.
    internal ReliefNeed? RecallNeedAt(SettlementState place)
    {
        var need = NeedAt(place);
        if (need is not { Urgent: true, Deadline: ReinforcementWindow } || place.Kind != SettlementKind.City)
            return need;
        var risk = sieges.Forecast(place);
        if (risk.Incoming <= place.Soldiers) return need;
        int deadline = sieges.ExtendedReliefDeadline(place);
        return deadline > need.Deadline && UrgentShortage(place, risk, deadline) > 0
            ? need with { Deadline = deadline } : need;
    }

    // Convoys can also serve outposts that do not qualify for a defensive sortie.
    internal ReliefNeed? ReliefShortageAt(SettlementState place)
    {
        var post = battlefield.Holdings.Homes[place.Id];
        if (post.Threat == 0 || sieges.Withdrawing(place)) return null;
        if (!post.ReliefChecked)
        {
            post.Relief = AssessRelief(place, post.Room);
            post.ReliefChecked = true;
        }
        return post.Relief;
    }

    private ReliefNeed? AssessRelief(SettlementState place, long space)
    {
        var risk = sieges.Forecast(place);
        long shortage = UrgentShortage(place, risk, risk.ReliefDeadline);
        if (shortage > 0) return new(place, shortage, space, true, risk.ReliefDeadline);
        if (risk.Total <= place.Soldiers) return null;
        long gap = battlefield.ReliefDefense(place, ResponseDays).Shortage(risk.Total);
        return gap > 0 ? new(place, gap, space, false, ResponseDays) : null;
    }

    private long UrgentShortage(SettlementState place, SiegeForecast risk, int deadline)
    {
        long floor = Math.Max(risk.TroopsToHold, sieges.GarrisonFloor(place, risk.Exposure));
        return Math.Max(risk.Incoming, floor) <= place.Soldiers ? 0 :
            battlefield.ReliefDefense(place, deadline).Shortage(risk.Incoming, floor);
    }

    internal sealed record ReliefColumn(ReturnMarch March, long Delivered, bool Emergency)
    {
        internal int Days => March.Route.Days;
        internal long Cost(int deadline) => Days + (March.Soldiers - Delivered) * deadline / March.Soldiers;
    }

    private ReliefColumn? ReliefFrom(SettlementState home, ReliefNeed need, OfficerState leader,
        long available, bool emergency = false)
    {
        long amount = Math.Min(available, Math.Min(need.Space, need.Shortage));
        if (amount <= 0 || formations.PlanReturn(home, need.Place, [leader], (uint)amount, need.Deadline) is not { } march)
            return null;
        long delivered = risks.ReturnRisk(march)?.Delivery(march.Soldiers) ?? march.Soldiers;
        return sieges.WorthRelief(need.Place, delivered, march.Route.Days) ? new(march, delivered, emergency) : null;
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
            if (emergency)
            {
                // Lend the last reserve only from a safe pass to its adjacent threatened city.
                if (!forces.Fortified(source) || source.Kind == SettlementKind.City || !need.Urgent ||
                    need.Place.Kind != SettlementKind.City || post.Threat != 0 || guard is not null ||
                    battlefield.IsAttackDestination(source.Id) || !forces.CanStartSettlementWork(source.Id) ||
                    forces.City(source.Id) != forces.City(need.Place.Id) && !forces.Geography.Borders(source.Id, need.Place.Id)) continue;
                usable = source.Soldiers;
            }
            var officers = AvailableCommanders(source.Id, guard);
            if (officers.Length == 0 || guard?.CommanderId is not null && officers.Length < 2) continue;
            if (ReliefFrom(source, need, officers[0], usable, emergency) is { } column) options.Add(column);
        }
        return options.OrderBy(o => o.Emergency)
            .ThenByDescending(o => battlefield.Holdings.Homes[o.March.Source.Id].Defends == need.Place.Id)
            .ThenBy(o => o.Cost(need.Deadline)).ThenBy(o => o.Days).ThenByDescending(o => o.March.Soldiers);
    }
}
