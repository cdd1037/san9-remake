using System.Collections.Immutable;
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
    private enum Purpose { Supply, LateStock, Forward }

    internal Dictionary<int, SupplyPost> SupplyPosts(ImmutableArray<Campaign> campaigns)
    {
        defenses.ReviewDefense();
        var priorities = new MilitaryPriorities(forces.CorpsId, campaigns, defenses.Priorities);
        return battlefield.Holdings.Homes.ToDictionary(p => p.Key, p => SupplyGoal(p.Value, priorities));
    }

    private SupplyPost SupplyGoal(Post garrison, MilitaryPriorities priorities)
    {
        var place = garrison.Place;
        var post = new SupplyPost(garrison, orders.Commitments.Available(place));
        if (post.Pressure > 0 && sieges.Withdrawing(place)) return post;
        var mission = priorities.Campaigns.FirstOrDefault(c => c.BaseId == place.Id &&
            (c.Preparing || c.Phase == CampaignPhase.Securing));
        post.Priority = priorities.At(place.Id);
        post.Front = garrison.Frontier || post.Pressure > 0 || mission is not null || post.Priority == SupportPriority.Exposed;

        post.Required = forces.BuildingReserve(place);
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
            post.CanStage = mission is null && place.Kind == SettlementKind.City && post.Pressure == 0 &&
                post.Present >= 2 && post.Shortage == 0 && post.Inbound == 0;
        }
        if (post.Pressure != 0 || post.Front && post.Inbound != 0 || place.Morale < 70 || battlefield.IsAttackDestination(place.Id)) return post;
        post.Surplus = Math.Max(0, post.Available - Math.Max(post.Required, garrison.Reserve));
        return post;
    }

    private bool CanStation(OfficerState officer) => officer.Status == OfficerStatus.Serving &&
        officer.Id != forces.Force.LeaderId && officer.Id != forces.Corps.LeaderId;

    private bool StationAt(SupplyPost source, SupplyPost target, OfficerState officer, bool forward) =>
        !target.SentRelief && forces.Direct(target.Place) && CanStation(officer) &&
        source.Staff > Math.Max(2, target.Staff + 1) &&
        (forward ? target.Front && source.Present >= 3 : target.Staff < Math.Clamp(1 + target.Required / 20000, 2, 4));

    private bool ReturnAtRisk(SettlementState place, int days)
    {
        // Conditions tick before unloading. A column already marching on the post can arrive first.
        if (place.ConfusionDaysRemaining > Math.Max(1, days)) return true;
        if (place.ConfusionDaysRemaining == 0 && !forces.CanStartSettlementWork(place.Id)) return true;
        foreach (var enemy in battlefield.Pressure(place.Id))
            if (navigation.ApproachDays(enemy, place.Id) <= days) return true;
        return false;
    }

    private OfficerState? ConvoyOfficer(SupplyPost donor, int? keep = null, long load = 0)
    {
        // A mobile reserve needs both its commander and a resident, even when
        // the convoy is still only being considered for a future assembly.
        var people = forces.People(donor.Place.Id);
        if (keep.HasValue && people.Length < 3) return null;
        long useful = load > ConvoySize && forces.Rules.TransportFormations is { } carrier
            ? Math.Min(load, forces.FormationCapacity((carrier.LandFormationId, carrier.NavalFormationId))) : 0;
        return people.Where(p => p.Id != keep && orders.Commitments.Free(p)).MinBy(p =>
        {
            var a = forces.Ability(p);
            long capacity = useful > ConvoySize ? Math.Min(useful, forces.Capacity(p)) : 0;
            return (p.Status != OfficerStatus.Serving, -capacity, (long)a.War + a.Intelligence + a.Politics + a.Leadership);
        });
    }

    private sealed record ConvoyPair(SupplyPost Donor, SupplyPost Target, OfficerState Officer, OfficerState? Spare,
        int MarchDays, long Distance);

    private IEnumerable<(SupplyPost Donor, OfficerState Officer, OfficerState? Spare)> ConvoySources(
        Dictionary<int, SupplyPost> posts)
    {
        foreach (var source in forces.WorkSources)
        {
            var donor = posts[source.Id];
            if (donor.Surplus <= 0 || ConvoyOfficer(donor) is not { } officer) continue;
            yield return (donor, officer, donor.CommanderId is null ? officer : ConvoyOfficer(donor, donor.CommanderId));
        }
    }

    private void PrepareRelief(Dictionary<int, SupplyPost> posts, bool cross)
    {
        foreach (var post in posts.Values)
        {
            if (!post.Front || post.Pressure == 0 || post.Room == 0 || !cross && !forces.Direct(post.Place)) continue;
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
        .ThenBy(p => !p.Target.Urgent && p.Donor.Present <= 1)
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
        var posts = SupplyPosts(orders.Campaigns);
        if (!forces.WorkSources.Any(s => posts[s.Id].Surplus > 0 && forces.People(s.Id).Length > 0)) return;
        PrepareRelief(posts, cross);
        var sources = ConvoySources(posts).ToArray();
        if (sources.Length == 0) return;
        var frontier = new FrontierSupply(forces, battlefield, navigation, garrisons);
        bool CanReceive(SupplyPost post) => cross || forces.Direct(post.Place);
        if (posts.Values.Any(p => p.CanStage && p.Room > 0 && CanReceive(p)))
        {
            var donors = sources.Where(s => s.Spare is not null).Select(s => s.Donor)
                .Where(p => (!p.Front || p.CanStage) && p.Unreserved > 0).ToArray();
            if (donors.Length > 0)
                frontier.Plan(posts.Values, target =>
                    CanReceive(target) && donors.Any(d => !d.Front ||
                        d != target && Earliest(d.Place, target.Place) <= ResponseDays));
        }
        var receivers = posts.Values.Where(p => (p.Front || p.SentRelief) && CanReceive(p) && p.Demand > 0 &&
            (p.Place.Kind == SettlementKind.City || p.Staff > 0 || p.Pressure > 0)).ToArray();
        var pairs = new List<ConvoyPair>();
        foreach (var (donor, person, spare) in sources)
        {
            var source = donor.Place;
            var choices = receivers.Where(r => r != donor && donor.AvailableFor(r) > 0 &&
                    (spare is not null || donor.CanReleaseTo(r)))
                .Select(r => new ConvoyPair(donor, r, person, spare, forces.MarchDays(source, r.Place),
                    MapCoordinates.Distance(forces.Rules.Place(source).Position, forces.Rules.Place(r.Place).Position)));
            pairs.AddRange(choices);
        }

        var used = new HashSet<int>();
        var fallback = new List<(ConvoyPair Pair, int Days)>();
        var delayed = new List<(ConvoyPair Pair, int Days)>();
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
            .ThenByDescending(p => p.Pair.Target.Urgent)
            .ThenBy(p => !p.Pair.Target.Urgent && p.Pair.Donor.Present <= 1)
            .ThenBy(p => p.Days))
        {
            if (!orders.More) return;
            TryDispatch(option.Pair, allowFallback: true);
        }

        // Late supplies compete only for stock still missing after all timely relief.
        foreach (var option in delayed.OrderBy(p => p.Pair.Donor.Present <= 1).ThenBy(p => p.Days))
        {
            if (!orders.More) return;
            TryDispatch(option.Pair, allowFallback: true, stockOnly: true);
        }

        // Move only a clear imbalance, and never enough to reverse it.
        if (!orders.More || forces.Force.IsBarbarian || forces.March is not { } march) return;
        long threshold = Math.Max(ConvoySize, forces.Policy.FrontierCityReserve);
        var idle = sources.Where(s => s.Spare is not null && !used.Contains(s.Donor.Place.Id))
            .Select(s => (s.Donor, Stock: s.Donor.Idle)).Where(s => s.Stock >= threshold).ToArray();
        if (idle.Length == 0) return;
        bool CanAdvance((SupplyPost Donor, long Stock) source, SupplyPost target) =>
            source.Donor != target && source.Donor.Inbound == 0 && (target.Front || !source.Donor.Front) &&
            source.Stock - target.Place.Soldiers >= threshold;
        var reserves = frontier.ForwardReserves(posts, target => CanReceive(target) &&
            !used.Contains(target.Place.Id) && idle.Any(d => CanAdvance(d, target)));
        foreach (var (target, need) in reserves.OrderByDescending(r => r.Target.Front)
            .ThenByDescending(r => r.Target.MobileTarget).ThenByDescending(r => r.Need))
        {
            if (used.Contains(target.Place.Id)) continue;
            foreach (var (donor, stock) in idle.Where(s => !used.Contains(s.Donor.Place.Id) && CanAdvance(s, target))
                .OrderBy(s => Earliest(s.Donor.Place, target.Place)).ThenByDescending(s => s.Stock))
            {
                if (!orders.More) return;
                long limit = Math.Min(target.Room, (stock - target.Place.Soldiers) / 2);
                if (ConvoyOfficer(donor, donor.CommanderId, limit) is not { } person) continue;
                long extra = StationAt(donor, target, person, forward: true)
                    ? Math.Min(forces.Capacity(person), forces.FormationCapacity(march)) : 0;
                long amount = Math.Min(limit, need + (extra >= MinimumAttack(target.Place) ? extra : 0));
                if (amount >= MinimumRoutineLoad && PlanConvoy(donor, target, person, amount,
                    Earliest(donor.Place, target.Place), purpose: Purpose.Forward) is { } plan &&
                    Send(donor, target, person, plan)) break;
            }
        }

        void TryDispatch(ConvoyPair pair, bool allowFallback, bool stockOnly = false)
        {
            var (donor, target, officer, spare, _, _) = pair;
            int home = donor.Place.Id;
            if (used.Contains(home) || target.Demand == 0 || donor.Front && donor.Inbound > 0 ||
                target.SentRelief && used.Contains(target.Place.Id) || !forces.CanStartSettlementWork(home)) return;
            // A previous arrival can end the emergency that released a reserve commander.
            var person = !stockOnly && donor.CanReleaseTo(target) ? officer : spare;
            if (person is null) return;
            long amount = stockOnly ? Math.Min(donor.Unreserved, Math.Min(target.Room, target.StockShortage))
                : Math.Min(donor.AvailableFor(target), target.Demand);
            if (amount <= 0) return;
            int earliest = Earliest(donor.Place, target.Place);
            if (!allowFallback && earliest > PreferredConvoyDays &&
                (donor.Place.Kind == SettlementKind.City || amount < donor.Place.Soldiers))
            {
                if (target.Shortage > 0) fallback.Add((pair, earliest));
                return;
            }
            if (amount > ConvoySize && (stockOnly || !target.Urgent))
                person = ConvoyOfficer(donor, donor.CommanderId, amount) ?? person;
            if (PlanConvoy(donor, target, person, amount, earliest,
                purpose: stockOnly ? Purpose.LateStock : Purpose.Supply) is not { } plan) return;
            if (!stockOnly && (plan.Days > target.ReliefBy || donor.Front && plan.Days > ResponseDays))
            {
                if (spare is not null && target.StockShortage > 0 && donor.Unreserved > 0)
                    delayed.Add((pair, plan.Days));
                return;
            }
            if (stockOnly && !sieges.CanHoldUntil(target.Place, plan.Days)) return;
            if (target.Urgent && !sieges.WorthRelief(target.Place, plan.Soldiers, plan.Days)) return;
            if (plan.Fallback)
            {
                if (target.Shortage == 0 || target.SentRelief) return;
                if (!allowFallback) { fallback.Add((pair, plan.Days)); return; }
            }
            Send(donor, target, person, plan, !stockOnly && target.Urgent);
        }

        bool Send(SupplyPost donor, SupplyPost target, OfficerState person, ConvoyPlan plan, bool urgent = false)
        {
            int home = donor.Place.Id;
            if (!urgent && !forces.Force.IsBarbarian &&
                !new CampaignCost(plan.Cost, plan.Daily(donor.Place), plan.Days).Covered(forces.Economy.Budget())) return false;
            GameCommand command = plan.March is { } march ? formations.ReturnCommand(march) :
                orders.Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence,
                    home, [person.Id], plan.Soldiers, target.Place.Id) { StationOfficers = plan.Station });
            if (!orders.Send(command)) return false;
            used.Add(home);
            target.Receive(plan.Soldiers, plan.Days);
            if (plan.Station) target.Staff++;
            donor.Staging = 0;
            return true;
        }
    }

    internal int Earliest(SettlementState from, SettlementState to) =>
        forces.Rules.TransportFormations is { } carrier
            ? navigation.TravelEstimate(from, to, (carrier.LandFormationId, carrier.NavalFormationId)) : int.MaxValue;

    private readonly record struct ConvoyPlan(uint Soldiers, int Days, long Cost, bool Station, bool Fallback,
        ReturnMarch? March = null)
    {
        internal long Daily(SettlementState home) =>
            FoodSupplyForecast.DeploymentExpenditure(home.Soldiers, Soldiers, 1, home.Wounded, home.ConsumesFood);
    }

    // A deadline for the complete delivery distinguishes a proposed assembly from a live order.
    // An assembly cannot rely on contested routes, last-resident exceptions or evacuating a post.
    private ConvoyPlan? PlanConvoy(SupplyPost donor, SupplyPost target, OfficerState officer, long amount,
        int earliest, long? assembleBy = null, Purpose purpose = Purpose.Supply)
    {
        var home = donor.Place;
        var destination = target.Place;
        bool urgent = purpose == Purpose.Supply && !assembleBy.HasValue && target.Urgent;
        bool forward = purpose == Purpose.Forward;
        if (urgent) amount = Math.Min(amount, Math.Max(ConvoySize, target.ReliefShortage));
        uint load = (uint)Math.Min(amount, forces.Capacity(officer));
        bool local = donor.Front && (!donor.CanSendFar || assembleBy.HasValue || !forward && target.StockShortage == 0);
        int deadline = local ? Math.Min(ResponseDays, target.Deadline) : target.Deadline;
        if (home.Kind != SettlementKind.City && load == home.Soldiers)
        {
            if (assembleBy.HasValue || formations.PlanReturn(home, destination, [officer], load, deadline) is not
                { Route.HostileRegion: false } march || march.Soldiers != load || risks.ReturnRisk(march) is not null)
                return null;
            return new(load, march.Route.Days, formations.DeploymentCost((march.Land, march.Naval)),
                true, march.Route.Days > PreferredConvoyDays, march);
        }

        if (forces.Rules.TransportFormations is not { } carrier) return null;
        var pair = (Land: carrier.LandFormationId, Naval: carrier.NavalFormationId);
        load = Math.Min(load, forces.FormationCapacity(pair));
        if (load == 0 || earliest > deadline) return null;
        bool station = StationAt(donor, target, officer, forward);
        bool Worthwhile(int days) => days <= deadline && (urgent || station || load >= MinimumRoutineLoad ||
            days <= 2 && (assembleBy.HasValue || target.Shortage > 0));
        if (!Worthwhile(earliest) || assembleBy is long limit &&
            earliest + (amount - 1) / load * ReinforcementWindow > limit) return null;
        if (!urgent && !station && earliest > PreferredConvoyDays && navigation.ExposedConvoy(home, destination)) return null;
        if (navigation.RouteFrom(home, pair.Land, pair.Naval, new(MilitaryOrderKind.Transport, null, destination.Id),
            soldiers: load) is not { Obstacle: false, HostileBuilding: false, HostileRegion: false } route ||
            !Worthwhile(route.Days)) return null;
        var risk = risks.AssessMarch(home, destination.Id, route, pair.Land, pair.Naval,
            load, forces.Ability(officer).Leadership, entering: true);
        if (risk is not null && (forward || donor.Front && route.Days > ResponseDays ||
            assembleBy.HasValue || risk.Sites.Count != 0 || risk.Opposition >= load ||
            risk.Delivery(load) < MinimumRoutineLoad)) return null;
        bool fallback = risk is not null || route.Days > PreferredConvoyDays;
        if (!station && (donor.Present <= 1 || !CanStation(officer)) && ReturnAtRisk(destination, route.Days))
        {
            if (!urgent || !CanStation(officer)) return null;
            fallback = true;
        }
        return new(load, route.Days, formations.DeploymentCost(pair), station, fallback);
    }

    internal (long Soldiers, int Days, long Cost, long Daily)? Replenishment(SupplyPost donor, SupplyPost target,
        long shortage, int earliest, long deadline)
    {
        long amount = Math.Min(donor.Unreserved, shortage);
        if (amount <= 0 || ConvoyOfficer(donor, donor.CommanderId, amount) is not { } officer ||
            PlanConvoy(donor, target, officer, amount, earliest, deadline) is not { } plan) return null;
        long trips = (amount - 1) / plan.Soldiers + 1;
        long arrival = plan.Days + (trips - 1) * ReinforcementWindow;
        return arrival > deadline || arrival > int.MaxValue ? null :
            (amount, (int)arrival, trips * plan.Cost, plan.Daily(donor.Place));
    }
}
