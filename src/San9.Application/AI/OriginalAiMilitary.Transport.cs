using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int ConvoySize = 10000;
    private const int PreferredConvoyDays = 45;
    private const int MinimumRoutineLoad = 2000;
    private const int ConvoyAlternatives = 3;

    // One ledger per work item. Confirmed arrivals claim space but do not supply a second convoy.
    private sealed class SupplyPost(SettlementState place)
    {
        public SettlementState Place => place;
        public int Staff;
        public bool Front;
        public long Pressure;
        public long Inbound;
        public long IncomingWounded;
        public long FieldCredit;
        public long Required;
        public long Staging;
        public long Surplus;
        public long Room => Math.Max(0, (long)Place.SoldierCapacity - Place.Soldiers - Place.Wounded - Inbound - IncomingWounded);
        public long Shortage => Math.Max(0, Required - Place.Soldiers - Inbound);
        public bool Urgent => Pressure > Place.Soldiers + Inbound;
        public long Demand => Math.Min(Room, Shortage > 0 ? Shortage : Inbound == 0 ? Staging : 0);
    }

    private Dictionary<int, SupplyPost> SupplyPosts()
    {
        var posts = World.Settlements.Where(p => p.OwnerId == Owner && CanReceive(p))
            .ToDictionary(p => p.Id, p => new SupplyPost(p));
        var arrivals = new Dictionary<int, SupplyPost>();
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != Owner || !FieldUnit(unit) || unit.EffectiveOrder is not { } order) continue;
            if (order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                order.SettlementId is int id && posts.TryGetValue(id, out var receiver))
            {
                receiver.Inbound += unit.Soldiers;
                receiver.IncomingWounded += unit.Wounded;
                if (order.Kind == MilitaryOrderKind.Return || order.StationOfficers)
                    arrivals.Add(unit.Id, receiver);
            }
            if (order.Kind == MilitaryOrderKind.Transport || order.Construction is { } plan &&
                Policy.OrdinaryFacilityIds.Contains(plan.FacilityTypeId)) continue;
            if (unit.ServicePlaceId is int service && posts.TryGetValue(service, out var origin))
                origin.FieldCredit += ((long)unit.Soldiers + unit.Wounded) / 2;
        }
        foreach (var officer in World.Officers)
        {
            if (officer.OwnerId != Owner || !officer.IsServing || officer.IsDormant) continue;
            if (officer.UnitId is int unit)
            {
                if (arrivals.TryGetValue(unit, out var destination)) destination.Staff++;
            }
            else if (officer.SettlementId is int home && posts.TryGetValue(home, out var post)) post.Staff++;
        }
        foreach (var post in posts.Values) SetSupplyGoals(post);
        return posts;
    }

    private void SetSupplyGoals(SupplyPost post)
    {
        var place = post.Place;
        var geography = Geography;
        long largest = 0;
        bool frontier = false;
        void Consider(SettlementState enemy)
        {
            if (enemy.OwnerId is not int force || !StrategicOpponent(force) || enemy.Durability <= 0 ||
                enemy.Facility?.BuilderUnitId is not null) return;
            frontier = true;
            largest = Math.Max(largest, enemy.Soldiers);
        }
        if (geography.Priority(place.Id, Owner))
            foreach (var other in Related(place.Id)) Consider(other);
        foreach (var neighbor in geography.Neighbors(place.Id))
            if (engine.GetSettlement(neighbor.Id) is { } other) Consider(other);
        post.Pressure = Pressure(place.Id, Advanced).Sum(u => (long)u.Soldiers);
        if (post.Pressure > 0 && Withdrawing(place)) return;
        post.Front = frontier || post.Pressure > 0;

        bool city = place.Kind == SettlementKind.City;
        long reserve = BuildingReserve(place);
        long nearby = city ? largest : Math.Min(largest / 2, Fortified(place) ? 40000 : 20000);
        post.Required = Math.Max(reserve, Math.Max(nearby, post.Pressure));
        if (post.Front)
        {
            post.Required = Math.Max(post.Required, Fortified(place) ? 10000 : 5000);
            // Only a staffed city can assemble a follow-up army. Stop concentrating troops once
            // a full first wave and reserve are present, even when rear cities remain rich.
            if (city && post.Staff >= 2 && post.Shortage == 0)
            {
                long staging = Math.Min(100000, reserve + Math.Min(6, post.Staff - 1) * (long)ConvoySize);
                post.Staging = Math.Clamp(staging - place.Soldiers, 0, ConvoySize);
            }
        }
        if (post.Pressure != 0 || post.Front && post.Inbound != 0 || place.Morale < 70 || IsAttackDestination(place.Id)) return;
        long available = place.Soldiers - post.Required;
        if (city && available + place.Wounded / 2 + post.FieldCredit < ConvoySize) return;
        // An exposed donor keeps an extra team at home. Wounded and field troops are never loaded.
        post.Surplus = Math.Max(0, available - (post.Front ? ConvoySize : 0));
    }

    private bool StationAt(SupplyPost source, SupplyPost target, OfficerState officer) =>
        Direct(target.Place) && officer.Status == OfficerStatus.Serving && officer.Id != Force.LeaderId &&
        officer.Id != Corps.LeaderId && source.Staff > Math.Max(2, target.Staff + 1) &&
        target.Staff < Math.Clamp(1 + target.Required / 20000, 2, 4);

    private OfficerState? ConvoyOfficer(int home) => People(home)
        .OrderBy(p => p.Status != OfficerStatus.Serving)
        .ThenBy(p => (long)Ability(p).War + Ability(p).Intelligence + Ability(p).Politics + Ability(p).Leadership).FirstOrDefault();

    private sealed record ConvoyPair(SupplyPost Donor, SupplyPost Target, OfficerState Officer, bool Local, long Distance);

    // Rank cheaply before routing. At most three pairs per source enter the route checks.
    private static IOrderedEnumerable<ConvoyPair> Prioritize(IEnumerable<ConvoyPair> pairs) => pairs
        .OrderByDescending(p => p.Target.Urgent)
        .ThenByDescending(p => p.Target.Shortage > 0)
        .ThenBy(p => p.Donor.Front)
        .ThenByDescending(p => p.Local)
        .ThenByDescending(p => p.Target.Shortage)
        .ThenBy(p => p.Distance)
        .ThenByDescending(p => p.Donor.Surplus);

    private void Transport()
    {
        if (!More || !WorkSources.Any(s => s.Morale >= 70 && s.Soldiers > 0 && People(s.Id).Length > 0)) return;
        bool cross = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsTransport;
        var posts = SupplyPosts();
        var receivers = posts.Values.Where(p => p.Front && (cross || Direct(p.Place)) && p.Demand > 0 &&
            (p.Place.Kind == SettlementKind.City || p.Staff > 0 || p.Pressure > 0)).ToArray();
        if (receivers.Length == 0) return;

        var pairs = new List<ConvoyPair>();
        foreach (var source in WorkSources)
        {
            var donor = posts[source.Id];
            if (donor.Surplus <= 0 || ConvoyOfficer(source.Id) is not { } person) continue;
            var choices = receivers.Where(r => r.Place.Id != source.Id)
                .Select(r => new ConvoyPair(donor, r, person, Local(source.Id, r.Place.Id),
                    MapCoordinates.Distance(rules.Place(source).Position, rules.Place(r.Place).Position)))
                .Where(p => !donor.Front || p.Target.Shortage > 0 && p.Local);
            pairs.AddRange(Prioritize(choices).Take(ConvoyAlternatives));
        }

        var used = new HashSet<int>();
        var fallback = new List<(ConvoyPair Pair, int Days)>();
        foreach (var pair in Prioritize(pairs))
        {
            if (!More) return;
            TryDispatch(pair, allowFallback: false);
        }
        // Prefer safe, nearby routes. A longer journey or light field opposition can still justify a shipment.
        // Recompute the load, route, treasury and envelope if another command changed the world.
        foreach (var option in fallback.OrderByDescending(p => p.Pair.Target.Urgent).ThenBy(p => p.Days))
        {
            if (!More) return;
            TryDispatch(option.Pair, allowFallback: true);
        }

        void TryDispatch(ConvoyPair pair, bool allowFallback)
        {
            var (donor, target, person, _, _) = pair;
            int home = donor.Place.Id;
            if (used.Contains(home) || target.Demand == 0 || donor.Front && (donor.Inbound > 0 || target.Shortage == 0) ||
                !engine.CanStartSettlementWork(home)) return;
            long load = Math.Min(Math.Min(donor.Surplus, target.Demand), Math.Min(ConvoySize, Capacity(person)));
            if (load <= 0) return;
            if (!allowFallback && rules.TransportFormations is { } carrier &&
                (donor.Place.Kind == SettlementKind.City || load < donor.Place.Soldiers))
            {
                int earliest = TravelEstimate(donor.Place, target.Place, (carrier.LandFormationId, carrier.NavalFormationId));
                if (load < MinimumRoutineLoad && !target.Urgent && !StationAt(donor, target, person) &&
                    (earliest > 2 || target.Shortage == 0)) return;
                if (earliest > PreferredConvoyDays)
                {
                    if (target.Shortage > 0) fallback.Add((pair, earliest));
                    return;
                }
            }
            if (Convoy(donor, target, person, (uint)load) is not { } plan) return;
            if (plan.Days > PreferredConvoyDays || plan.Contested)
            {
                if (target.Shortage == 0) return;
                if (!allowFallback) { fallback.Add((pair, plan.Days)); return; }
            }
            if (plan.Command is TransportUnitCommand { Soldiers: < MinimumRoutineLoad } small &&
                !target.Urgent && !small.StationOfficers && (plan.Days > 2 || target.Shortage == 0)) return;
            used.Add(home);
            if (!Send(plan.Command)) return;
            target.Inbound += plan.Command is TransportUnitCommand convoy ? convoy.Soldiers : ((DeployUnitCommand)plan.Command).Soldiers;
            if (plan.Command is DeployUnitCommand or TransportUnitCommand { StationOfficers: true }) target.Staff++;
            donor.Staging = 0;
        }
    }

    private (GameCommand Command, int Days, bool Contested)? Convoy(SupplyPost donor, SupplyPost target, OfficerState person, uint amount)
    {
        var source = donor.Place;
        var destination = target.Place;
        if (source.Kind != SettlementKind.City && amount == source.Soldiers)
        {
            var plan = PlanSortie(source, [person], amount, new(MilitaryOrderKind.Return, null, destination.Id),
                destination, null, false, true, 0, Corps.Treasury.Money);
            return plan?.Route is { Obstacle: false, HostileBuilding: false, HostileRegion: false } &&
                ReturnRisk(source, plan) is null
                ? (plan.Command, plan.Route.Days, false) : null;
        }
        if (rules.TransportFormations is not { } pair) return null;
        amount = Math.Min(amount, rules.Formations[pair.LandFormationId].SoldierCapacity);
        if (pair.NavalFormationId is int naval) amount = Math.Min(amount, rules.Formations[naval].SoldierCapacity);
        if (amount == 0 || RouteFrom(source, pair.LandFormationId, pair.NavalFormationId,
                new(MilitaryOrderKind.Transport, null, destination.Id), soldiers: amount) is not
                { Obstacle: false, HostileBuilding: false, HostileRegion: false } route) return null;
        var risk = AssessMarch(source, destination.Id, route, pair.LandFormationId, pair.NavalFormationId,
            amount, Ability(person).Leadership, entering: true);
        if (risk is not null && (risk.Sites.Count != 0 || risk.Opposition >= amount ||
            risk.Delivery(amount) < MinimumRoutineLoad)) return null;
        return (Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence, source.Id,
            [person.Id], amount, destination.Id) { StationOfficers = StationAt(donor, target, person) }), route.Days, risk is not null);
    }
}
