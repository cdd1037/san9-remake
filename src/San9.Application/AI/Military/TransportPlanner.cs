using San9.Application.AI.Military.Defense;
using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

internal sealed class TransportPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, SiegeAssessment sieges, GarrisonIntel garrisons,
    FormationPlanner formations, DefenseAssignments defenses)
{
    private const int PreferredConvoyDays = 45;

    internal Dictionary<int, SupplyPost> SupplyPosts()
    {
        defenses.ReviewDefense();
        var posts = battlefield.Holdings.Homes.ToDictionary(p => p.Key, p => new SupplyPost(p.Value));
        foreach (var post in posts.Values) SetSupplyGoals(post);
        return posts;
    }

    private void SetSupplyGoals(SupplyPost post)
    {
        var place = post.Place;
        var garrison = battlefield.Holdings.Homes[place.Id];
        if (post.Pressure > 0 && sieges.Withdrawing(place)) return;
        var mission = orders.Campaigns.FirstOrDefault(c => c.BaseId == place.Id && (c.Preparing || c.Phase == CampaignPhase.Securing));
        post.Priority = new MilitaryPriorities(forces.CorpsId, orders.Campaigns, defenses.Priorities).At(place.Id);
        var focus = defenses.Priorities.FirstOrDefault(d => d.PlaceId == place.Id);
        post.Front = garrison.Frontier || post.Pressure > 0 || mission is not null || focus is not null;

        bool city = place.Kind == SettlementKind.City;
        long reserve = forces.BuildingReserve(place);
        post.Required = reserve;
        if (post.Front)
        {
            long guard = Math.Max(garrison.LocalGuard, MinimumAttack(place));
            post.Required = Math.Max(post.Required, guard);
            // Healing can offset routine stock or assembly demand, never a live defense.
            // Neither healing nor planned recruitment makes a donor's surplus larger.
            long local = garrison.Recovery;
            if (mission?.Preparation is { } assembly)
            {
                local += Math.Max(0, assembly.RecruitUntil - (long)place.Soldiers);
                post.Required = Math.Max(post.Required, assembly.RequiredGarrison);
            }
            post.LocalReplenishment = Math.Min(local, post.Required - guard);
            // Limit routine staging to commanders actually stationed at the front.
            if (mission is null && city && post.Staff >= 2 && post.Shortage == 0)
            {
                long staging = Math.Max(reserve, MinimumAttack(place)) + garrisons.RoutineStaging(place) - garrison.Recovery;
                post.Staging = Math.Clamp(staging - place.Soldiers, 0, ConvoySize);
            }
        }
        if (post.Pressure != 0 || post.Front && post.Inbound != 0 || place.Morale < 70 || battlefield.IsAttackDestination(place.Id)) return;
        long available = place.Soldiers - Math.Max(post.Required, garrison.Reserve);
        foreach (var campaign in orders.Campaigns)
        {
            foreach (var departure in campaign.Pending)
                if (departure.HomeId == place.Id) available -= departure.Soldiers;
            foreach (var backup in campaign.Reserves)
                if (backup.HomeId == place.Id) available -= backup.Soldiers;
        }
        // An exposed donor keeps an extra team at home. Wounded and field troops are never loaded.
        post.Surplus = Math.Max(0, available - (post.Front ? ConvoySize : 0));
    }

    private bool CanStation(OfficerState officer) => officer.Status == OfficerStatus.Serving &&
        officer.Id != forces.Force.LeaderId && officer.Id != forces.Corps.LeaderId;

    internal bool StationAt(SupplyPost source, SupplyPost target, OfficerState officer) =>
        !target.SentRelief && forces.Direct(target.Place) && CanStation(officer) &&
        source.Staff > Math.Max(2, target.Staff + 1) &&
        target.Staff < Math.Clamp(1 + target.Required / 20000, 2, 4);

    private bool ReturnAtRisk(SettlementState place, int days)
    {
        // Conditions tick before unloading. A column already marching on the post can arrive first.
        if (place.ConfusionDaysRemaining > Math.Max(1, days)) return true;
        if (place.ConfusionDaysRemaining == 0 && !forces.CanStartSettlementWork(place.Id)) return true;
        foreach (var enemy in battlefield.Pressure(place.Id))
            if (navigation.ApproachDays(enemy, place.Id) <= days) return true;
        return false;
    }

    internal OfficerState? ConvoyOfficer(int home, int? keep = null) => forces.People(home)
        .Where(p => p.Id != keep && orders.ReservedOfficers?.Contains(p.Id) != true)
        .OrderBy(p => p.Status != OfficerStatus.Serving)
        .ThenBy(p =>
        {
            var ability = forces.Ability(p);
            return (long)ability.War + ability.Intelligence + ability.Politics + ability.Leadership;
        }).FirstOrDefault();

    private sealed record ConvoyPair(SupplyPost Donor, SupplyPost Target, OfficerState Officer, OfficerState? Spare,
        int MarchDays, long Distance);

    private void PrepareRelief(Dictionary<int, SupplyPost> posts, bool cross)
    {
        foreach (var post in posts.Values)
        {
            if (!post.Front || post.Pressure == 0 || post.Room == 0 || !cross && !forces.Direct(post.Place) ||
                post.Demand == 0 && post.Pressure <= post.Place.Soldiers) continue;
            post.SetRelief(sieges.Forecast(post.Place), defenses.ReliefShortageAt(post.Place));
        }

        // Only a fresh sortie to a threatened post can draw replacements. A transport
        // or an older returning column must not start another link in the chain.
        foreach (var unit in forces.World.Units)
        {
            if (unit.HasEnteredDailyCycle || !Active(unit) || !forces.Direct(unit) ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.Return, SettlementId: int to } ||
                !posts.TryGetValue(to, out var target) || target.Pressure == 0 || !target.Front) continue;
            if (unit.ServicePlaceId is not int from || !posts.TryGetValue(from, out var home) ||
                home.Front || home.Pressure > 0 || home.Place.Kind != SettlementKind.City || !forces.Direct(home.Place) ||
                battlefield.IsAttackDestination(from) || !forces.CanStartSettlementWork(from) || forces.People(from).Length == 0) continue;
            home.RecordReliefSent(unit.Soldiers);
        }
    }

    // Rank once, then stop checking a donor after its first accepted order.
    // Blocked or already supplied destinations cannot hide another viable route.
    private static IOrderedEnumerable<ConvoyPair> Prioritize(IEnumerable<ConvoyPair> pairs) => pairs
        .OrderByDescending(p => p.Target.Urgent)
        .ThenByDescending(p => p.Target.Shortage > 0)
        .ThenByDescending(p => p.Target.Priority)
        .ThenBy(p => p.Donor.Front)
        .ThenByDescending(p => p.MarchDays <= ResponseDays)
        .ThenByDescending(p => p.Target.Shortage)
        .ThenBy(p => p.MarchDays)
        .ThenBy(p => p.Distance)
        .ThenByDescending(p => p.Donor.Surplus);

    internal void Transport()
    {
        if (!orders.More || !forces.WorkSources.Any(s => s.Morale >= 70 && s.Soldiers > 0 && forces.People(s.Id).Length > 0)) return;
        bool cross = AiPermissions.CorpsOptions(forces.World, forces.Companion, forces.Owner).CrossCorpsTransport;
        var posts = SupplyPosts();
        if (!forces.WorkSources.Any(s => posts[s.Id].Surplus > 0 && forces.People(s.Id).Length > 0)) return;
        PrepareRelief(posts, cross);
        var receivers = posts.Values.Where(p => (p.Front || p.SentRelief) && (cross || forces.Direct(p.Place)) && p.Demand > 0 &&
            (p.Place.Kind == SettlementKind.City || p.Staff > 0 || p.Pressure > 0)).ToArray();
        if (receivers.Length == 0) return;

        var pairs = new List<ConvoyPair>();
        foreach (var source in forces.WorkSources)
        {
            var donor = posts[source.Id];
            if (donor.Surplus <= 0 || ConvoyOfficer(source.Id) is not { } person) continue;
            var spare = donor.CommanderId is null ? person :
                forces.People(source.Id).Length < 3 ? null : ConvoyOfficer(source.Id, donor.CommanderId);
            var choices = receivers.Where(r => r.Place.Id != source.Id && donor.AvailableFor(r) > 0 &&
                    (spare is not null || donor.CanReleaseTo(r)))
                .Select(r => new ConvoyPair(donor, r, person, spare, forces.MarchDays(source, r.Place),
                    MapCoordinates.Distance(forces.Rules.Place(source).Position, forces.Rules.Place(r.Place).Position)))
                .Where(p => !donor.Front || p.Target.Shortage > 0);
            pairs.AddRange(choices);
        }

        var used = new HashSet<int>();
        var fallback = new List<(ConvoyPair Pair, int Days)>();
        foreach (var pair in Prioritize(pairs))
        {
            if (!orders.More) return;
            // Even fallback routes to the front take precedence over replacing a relief column.
            if (pair.Target.SentRelief) { fallback.Add((pair, pair.MarchDays)); continue; }
            TryDispatch(pair, allowFallback: false);
        }
        // Prefer safe, nearby routes. A longer journey or light field opposition can still justify a shipment.
        // Recompute the load, route, treasury and envelope if another command changed the world.
        foreach (var option in fallback.OrderBy(p => p.Pair.Target.SentRelief)
            .ThenByDescending(p => p.Pair.Target.Urgent).ThenBy(p => p.Days))
        {
            if (!orders.More) return;
            TryDispatch(option.Pair, allowFallback: true);
        }

        void TryDispatch(ConvoyPair pair, bool allowFallback)
        {
            var (donor, target, officer, spare, _, _) = pair;
            int home = donor.Place.Id;
            if (used.Contains(home) || target.Demand == 0 || donor.Front && (donor.Inbound > 0 || target.Shortage == 0) ||
                target.SentRelief && used.Contains(target.Place.Id) || !forces.CanStartSettlementWork(home)) return;
            // A previous arrival can end the emergency that released a reserve commander.
            var person = donor.CanReleaseTo(target) ? officer : spare;
            if (person is null) return;
            long surplus = donor.AvailableFor(target);
            long load = Math.Min(Math.Min(surplus, target.Demand), Math.Min(ConvoySize, forces.Capacity(person)));
            if (load <= 0) return;
            if (forces.Rules.TransportFormations is { } carrier &&
                (donor.Place.Kind == SettlementKind.City || load < donor.Place.Soldiers))
            {
                int earliest = navigation.TravelEstimate(donor.Place, target.Place, (carrier.LandFormationId, carrier.NavalFormationId));
                if (!WorthShipping(donor, target, person, (uint)load, earliest, assembling: false)) return;
                if (!allowFallback && earliest > PreferredConvoyDays)
                {
                    if (target.Shortage > 0) fallback.Add((pair, earliest));
                    return;
                }
            }
            if (Convoy(donor, target, person, (uint)load) is not { } plan) return;
            if (plan.Days > target.Deadline || donor.Front && plan.Days > ResponseDays) return;
            bool fallbackOnly = plan.Days > PreferredConvoyDays || plan.Contested;
            bool canStation = CanStation(person);
            if (plan.Command is TransportUnitCommand { StationOfficers: false } &&
                (donor.Present <= 1 || !canStation) && ReturnAtRisk(target.Place, plan.Days))
            {
                // Only an outstanding relief gap can justify risking the last ordinary officer.
                if (!target.Urgent || !canStation) return;
                fallbackOnly = true;
            }
            if (fallbackOnly)
            {
                if (target.Shortage == 0 || target.SentRelief) return;
                if (!allowFallback) { fallback.Add((pair, plan.Days)); return; }
            }
            if (plan.Command is TransportUnitCommand { Soldiers: < MinimumRoutineLoad } small &&
                !target.Urgent && !small.StationOfficers && (plan.Days > 2 || target.Shortage == 0)) return;
            if (!target.Urgent && !forces.Force.IsBarbarian)
            {
                var account = forces.Economy.Budget();
                long daily = FoodSupplyForecast.DeploymentExpenditure(donor.Place.Soldiers, plan.Soldiers, 1,
                    donor.Place.Wounded, donor.Place.ConsumesFood);
                if (!new CampaignCost(plan.Cost, daily, plan.Days).Covered(account)) return;
            }
            if (!orders.Send(plan.Command)) return;
            used.Add(home);
            target.Receive(plan.Soldiers);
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
            var plan = formations.PlanSortie(source, [person], amount, new(MilitaryOrderKind.Return, null, destination.Id),
                destination, null, false, true, 0, forces.Corps.Treasury.Money);
            return plan?.Route is { Obstacle: false, HostileBuilding: false, HostileRegion: false } &&
                risks.ReturnRisk(source, plan) is null
                ? new(plan.Command, plan.Command.Soldiers, plan.Route.Days, false, formations.Cost(plan.Command)) : null;
        }
        if (Shipment(source, destination, person, amount) is not { } shipment) return null;
        return new(orders.Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence, source.Id,
            [person.Id], shipment.Soldiers, destination.Id) { StationOfficers = StationAt(donor, target, person) }),
            shipment.Soldiers, shipment.Days, shipment.Contested, shipment.Cost);
    }

    // Use the fastest possible arrival to reject a proposal before routing. The
    // final load, arrival and transit risk still have to pass the actual checks.
    internal bool WorthShipping(SupplyPost source, SupplyPost target, OfficerState officer, uint load, int earliest, bool assembling)
    {
        if (earliest > target.Deadline) return false;
        if (source.Front && earliest > ResponseDays) return false;
        if (!assembling && target.Urgent) return true;
        bool small = load < MinimumRoutineLoad && (earliest > 2 || !assembling && target.Shortage == 0);
        if (!small && earliest <= PreferredConvoyDays) return true;
        return StationAt(source, target, officer) || !small && !navigation.ExposedConvoy(source.Place, target.Place);
    }

    // The assembly forecast can inspect a shipment without drawing tactics or issuing a command.
    internal (uint Soldiers, int Days, bool Contested, long Cost)? Shipment(SettlementState source, SettlementState destination,
        OfficerState person, uint amount)
    {
        if (forces.Rules.TransportFormations is not { } pair) return null;
        amount = Math.Min(amount, forces.Rules.Formations[pair.LandFormationId].SoldierCapacity);
        if (pair.NavalFormationId is int naval) amount = Math.Min(amount, forces.Rules.Formations[naval].SoldierCapacity);
        if (amount == 0 || navigation.RouteFrom(source, pair.LandFormationId, pair.NavalFormationId,
                new(MilitaryOrderKind.Transport, null, destination.Id), soldiers: amount) is not
                { Obstacle: false, HostileBuilding: false, HostileRegion: false } route) return null;
        var risk = risks.AssessMarch(source, destination.Id, route, pair.LandFormationId, pair.NavalFormationId,
            amount, forces.Ability(person).Leadership, entering: true);
        if (risk is not null && (risk.Sites.Count != 0 || risk.Opposition >= amount ||
            risk.Delivery(amount) < MinimumRoutineLoad)) return null;
        return (amount, route.Days, risk is not null, formations.DeploymentCost((pair.LandFormationId, pair.NavalFormationId)));
    }
}
