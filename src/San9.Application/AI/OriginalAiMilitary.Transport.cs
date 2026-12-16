using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int ConvoySize = 10000;
    private const int PreferredConvoyDays = 45;
    private const int MinimumRoutineLoad = 2000;

    // One ledger per work item. Confirmed arrivals claim space but do not supply a second convoy.
    private sealed class SupplyPost(Post home)
    {
        public SettlementState Place => home.Place;
        public int Staff = home.Staff;
        public bool Front;
        public SupportPriority Priority;
        public long Pressure => home.Threat;
        public long Inbound = home.Incoming;
        public long FieldCredit => home.FieldCredit;
        public long Required;
        public long LocalRecruits;
        public long Staging;
        public long Surplus;
        public long Unreserved => Math.Min(Surplus, Math.Max(0, Place.Soldiers - home.Guard));
        public int? CommanderId => home.CommanderId;
        public bool CanReleaseTo(SupplyPost target) => home.Covers(target.Place.Id, target.Urgent);
        public long Room => Math.Max(0, home.Room - (Inbound - home.Incoming));
        public long Shortage => Math.Max(0, Required - Place.Soldiers - Inbound - LocalRecruits);
        public bool Urgent => Pressure > Place.Soldiers + Inbound;
        public long Demand => Math.Min(Room, Shortage > 0 ? Shortage : Inbound == 0 ? Staging : 0);
    }

    private Dictionary<int, SupplyPost> SupplyPosts()
    {
        ReviewDefense();
        var posts = Holdings.Homes.ToDictionary(p => p.Key, p => new SupplyPost(p.Value));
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
            // An idle stack behind the border is not a field army. Actual attacks
            // below still count at full strength, even when several converge.
            long border = Math.Min(enemy.Soldiers, Policy.FrontierCityReserve);
            largest = Math.Max(Math.Max(largest, border), MobileThreat(enemy, Holdings, 100, largest));
        }
        if (geography.Priority(place.Id, Owner))
            foreach (var other in Related(place.Id)) Consider(other);
        foreach (var neighbor in geography.Neighbors(place.Id))
            if (engine.GetSettlement(neighbor.Id) is { } other) Consider(other);
        if (post.Pressure > 0 && Withdrawing(place)) return;
        var mission = Campaigns.FirstOrDefault(c => c.BaseId == place.Id && (c.Preparing || c.Phase == CampaignPhase.Securing));
        post.Priority = new OriginalAiPriorities(corpsId, Campaigns, Defenses).At(place.Id);
        var focus = Defenses.FirstOrDefault(d => d.PlaceId == place.Id);
        post.Front = frontier || post.Pressure > 0 || mission is not null || focus is not null;

        bool city = place.Kind == SettlementKind.City;
        long reserve = BuildingReserve(place);
        long nearby = city ? largest : Math.Min(largest / 2, Fortified(place) ? 40000 : 20000);
        post.Required = Math.Max(reserve, Math.Max(nearby, post.Pressure));
        if (focus is { Attacked: false } exposure)
            post.Required = Math.Max(post.Required, place.Soldiers + post.Inbound + exposure.Shortage);
        if (post.Front)
        {
            post.Required = Math.Max(post.Required, Fortified(place) ? 10000 : 5000);
            if (mission?.Preparation is { } assembly)
            {
                // Local recruitment never replaces a defensive shortage and is not
                // surplus that could be loaded onto a different convoy.
                post.LocalRecruits = Math.Max(0, Math.Min(assembly.RecruitUntil - (long)place.Soldiers,
                    assembly.RequiredGarrison - post.Required));
                post.Required = Math.Max(post.Required, assembly.RequiredGarrison);
            }
            // Only a staffed city can assemble a follow-up army. Stop concentrating troops once
            // a full first wave and reserve are present, even when rear cities remain rich.
            if (mission is null && city && post.Staff >= 2 && post.Shortage == 0)
            {
                long staging = Math.Max(reserve, MinimumAttack(place)) + Commandable(place, Force);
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

    private OfficerState? ConvoyOfficer(int home, int? keep = null) => People(home).Where(p => p.Id != keep)
        .OrderBy(p => p.Status != OfficerStatus.Serving)
        .ThenBy(p => (long)Ability(p).War + Ability(p).Intelligence + Ability(p).Politics + Ability(p).Leadership).FirstOrDefault();

    private sealed record ConvoyPair(SupplyPost Donor, SupplyPost Target, OfficerState Officer, bool Local, long Distance);

    // Rank once, then stop checking a donor after its first accepted order.
    // Blocked or already supplied destinations cannot hide another viable route.
    private static IOrderedEnumerable<ConvoyPair> Prioritize(IEnumerable<ConvoyPair> pairs) => pairs
        .OrderByDescending(p => p.Target.Urgent)
        .ThenByDescending(p => p.Target.Shortage > 0)
        .ThenByDescending(p => p.Target.Priority)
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
            var spare = donor.CommanderId is null ? person :
                People(source.Id).Length < 3 ? null : ConvoyOfficer(source.Id, donor.CommanderId);
            var choices = receivers.Where(r => r.Place.Id != source.Id &&
                    (donor.Unreserved > 0 && spare is not null || donor.CanReleaseTo(r)))
                .Select(r => new ConvoyPair(donor, r, donor.CanReleaseTo(r) ? person : spare!, Local(source.Id, r.Place.Id),
                    MapCoordinates.Distance(rules.Place(source).Position, rules.Place(r.Place).Position)))
                .Where(p => !donor.Front || p.Target.Shortage > 0 && p.Local);
            pairs.AddRange(choices);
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
            long surplus = donor.CanReleaseTo(target) ? donor.Surplus : donor.Unreserved;
            long load = Math.Min(Math.Min(surplus, target.Demand), Math.Min(ConvoySize, Capacity(person)));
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
            if (!target.Urgent && !Force.IsBarbarian)
            {
                var account = Economy.Budget();
                long daily = FoodSupplyForecast.DeploymentExpenditure(donor.Place.Soldiers, plan.Soldiers, 1,
                    donor.Place.Wounded, donor.Place.ConsumesFood);
                if (!new CampaignCost(plan.Cost, daily, plan.Days).Covered(account)) return;
            }
            used.Add(home);
            if (!Send(plan.Command)) return;
            target.Inbound += plan.Soldiers;
            if (plan.Command is DeployUnitCommand or TransportUnitCommand { StationOfficers: true }) target.Staff++;
            donor.Staging = 0;
        }
    }

    private sealed record ConvoyOrder(GameCommand Command, uint Soldiers, int Days, bool Contested, long Cost);

    private ConvoyOrder? Convoy(SupplyPost donor, SupplyPost target, OfficerState person, uint amount)
    {
        var source = donor.Place;
        var destination = target.Place;
        if (source.Kind != SettlementKind.City && amount == source.Soldiers)
        {
            var plan = PlanSortie(source, [person], amount, new(MilitaryOrderKind.Return, null, destination.Id),
                destination, null, false, true, 0, Corps.Treasury.Money);
            return plan?.Route is { Obstacle: false, HostileBuilding: false, HostileRegion: false } &&
                ReturnRisk(source, plan) is null
                ? new(plan.Command, plan.Command.Soldiers, plan.Route.Days, false, Cost(plan.Command)) : null;
        }
        if (Shipment(source, destination, person, amount) is not { } shipment) return null;
        return new(Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence, source.Id,
            [person.Id], shipment.Soldiers, destination.Id) { StationOfficers = StationAt(donor, target, person) }),
            shipment.Soldiers, shipment.Days, shipment.Contested, shipment.Cost);
    }

    // The assembly forecast can inspect a shipment without drawing tactics or issuing a command.
    private (uint Soldiers, int Days, bool Contested, long Cost)? Shipment(SettlementState source, SettlementState destination,
        OfficerState person, uint amount)
    {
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
        return (amount, route.Days, risk is not null, DeploymentCost((pair.LandFormationId, pair.NavalFormationId)));
    }
}
