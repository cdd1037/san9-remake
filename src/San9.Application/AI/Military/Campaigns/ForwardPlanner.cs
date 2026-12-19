using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Application.AI.Military.Offense;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Campaigns;

internal sealed record ForwardPlan(SettlementState Stop, List<Allocation> Columns, int[] Partners,
    long Soldiers, int Days, int? DirectDays);

// Forecast both legs without drawing companions or issuing either order. Only the
// winning proposal gets a deployment batch, and that batch ends at the friendly post.
internal sealed class ForwardPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, AssaultEstimate estimates,
    TacticSelection selection, FormationPlanner formations, MarchApproach approaches)
{
    internal IEnumerable<Post> Stops(Objective goal, Reserves reserves, CampaignTurn turn)
    {
        if (goal.Place is not { Kind: SettlementKind.City, OwnerId: not null, Soldiers: > 0 } ||
            goal.Committed > 0 || !forces.Policy.Formations.ContainsKey(AiFormationRole.March) ||
            turn.Continuing.Any(c => c.ObjectiveId == goal.Place.Id || c.TargetId == goal.Place.Id)) yield break;

        foreach (var post in goal.Bases)
        {
            var stop = post.Place;
            if (turn.Occupied.Contains(stop.Id) || post.Threat > 0 || post.Incoming > 0 ||
                post.Room < MinimumAttack(stop) || stop.Soldiers < post.Hold(goal.Place.Id) ||
                stop.Soldiers > 0 && stop.Morale < AttackMorale || !forces.Geography.Borders(stop.Id, goal.Place.Id) ||
                !forces.CanStartSettlementWork(stop.Id) || reserves.Musters.Holds(stop.Id, goal, goal.Place.Id) ||
                battlefield.IsAttackDestination(stop.Id) || battlefield.Pressure(stop.Id).Length > 0) continue;
            yield return post;
        }
    }

    private (int Land, int? Naval)? Siege(AttackOrigin lead, SettlementState target, int speed)
    {
        var area = forces.Rules.SettlementArea(target);
        int? ship = forces.Rules.BasicNavalFormationId;
        bool weak = target.Durability is > 0 and < 200 && target.Soldiers >= 10000;
        var siege = forces.Rules.Formations.Values.Where(f => forces.IsSiege(f.Id) && f.Combat is not null &&
                f.MovementBudget > 0 && f.MovementBudget < speed && forces.Rules.ValidFormationPair(f.Id, ship) &&
                forces.Rules.CanSelectFormation(forces.Force, f.Id) && forces.Rules.CanAttackTarget(f.Attack, area, true) &&
                (f.RequiredTacticId is not int tactic || selection.HasTactic(lead.Officers, tactic)))
            .MaxBy(f => (weak ? f.Combat!.AgainstWalls : f.Combat!.AgainstGarrison, -f.Id));
        return siege is null ? null : (siege.Id, ship);
    }

    internal ForwardPlan? Best(Objective goal, Post[] stops, Reserves reserves, Assault? direct, AiGroup group)
    {
        if (stops.Length == 0 || direct?.Need.Support.Total > 0 ||
            direct is null && battlefield.Committed(goal.Place, int.MaxValue).Total > 0) return null;
        var target = goal.Place;
        int march = forces.Policy.Formations[AiFormationRole.March];
        var ship = forces.Rules.BasicNavalFormationId;
        if (!forces.Rules.ValidFormationPair(march, ship) || !forces.Rules.CanSelectFormation(forces.Force, march)) return null;
        var fast = forces.Rules.Formations[march];
        var available = reserves.For(target, goal).Where(o =>
            !battlefield.IsAttackDestination(o.Place.Id) && battlefield.Pressure(o.Place.Id).Length == 0).ToArray();
        var donors = available.Where(o => o.Place.Kind == SettlementKind.City).ToArray();
        if (donors.Length == 0) return null;
        var policy = estimates.PolicyFor(target, group);
        var need = estimates.Assess(target, policy, ReinforcementWindow);
        if (need.TooLate(ReinforcementWindow + 1, goal.Directed)) return null;
        long required = need.Total;
        if (available.Sum(o => o.Potential) < required) return null;

        // A direct wave can fail its strength check before any of its routes are
        // opened. Only look up these routes if a forward proposal needs support.
        List<AttackSource>? partners = null;
        List<AttackSource> Partners() => partners ??= available
            .Where(o => goal.Bases.Any(b => b.Place.Id == o.Place.Id))
            .Select(o => direct is null ? approaches.Approach(o, target, null) :
                direct.Sources.FirstOrDefault(s => s.Origin.Place.Id == o.Place.Id))
            .OfType<AttackSource>().Where(s => s.Risk is null)
            .OrderByDescending(s => s.Value(s.Origin.Potential)).ToList();

        var pair = (Land: march, Naval: ship);
        var lead = donors.MaxBy(o => o.Potential)!;
        if (Siege(lead, target, fast.MovementBudget) is not { } siege) return null;
        ForwardPlan? best = null;
        var candidates = stops.Select(post =>
        {
            var stop = post.Place;
            int last = navigation.TravelEstimate(stop, target, siege);
            // A nearby source can meet the staged column at the objective instead.
            // Do not send it backwards or across the front to join a faster army.
            var sources = new List<AttackSource>();
            foreach (var origin in donors)
            {
                var home = origin.Place;
                if (home.Id == stop.Id || !forces.CanStage(home, stop, false)) continue;
                int first = navigation.TravelEstimate(home, stop, pair);
                int straight = navigation.TravelEstimate(home, target, siege);
                if (straight <= last) continue;
                sources.Add(new(origin, first, null));
            }
            long lower = sources.Count == 0 ? long.MaxValue : (long)NextTurn(sources.Min(s => s.Days)) + last;
            return (post, sources, lower);
        }).OrderBy(c => c.lower).ThenBy(c => c.post.Place.Id);
        foreach (var (post, sources, lower) in candidates)
        {
            if (lower > (best?.Days ?? int.MaxValue)) break;
            if (Review(goal, post, sources, pair, siege, policy, required, direct, Partners) is not { } plan) continue;
            if (best is null || plan.Days < best.Days) best = plan;
        }
        return best is null || need.TooLate(best.Days, goal.Directed) ? null : best;
    }

    private List<Allocation> StageColumns(SettlementState target, List<AttackSource> sources, long demand, long required,
        (int Land, int? Naval) siege, Assault? direct, out int? directDays)
    {
        // Optimistic travel can assume water speed even on land. Check the
        // selected columns on their real siege routes before assigning roles.
        var columns = estimates.Allocate(target, sources, demand, required);
        directDays = null;
        if (direct is null) return columns;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        foreach (var source in columns.Select(c => c.Source).Distinct().ToArray())
        {
            var origin = source.Origin;
            if (!direct.Sources.Any(s => s.Origin.Place.Id == origin.Place.Id)) continue;
            uint strength = (uint)Math.Min(origin.Potential, forces.Capacity(origin.Officers[0]));
            if (navigation.RouteFrom(origin.Place, siege.Land, siege.Naval, attack, forces.Policies(), strength) is not
                { HostileBuilding: false, Obstacle: false, EndsOnWater: false } path) continue;
            if (path.Days < 3 * ReinforcementWindow) columns.RemoveAll(c => c.Source == source);
            else directDays = Math.Max(directDays ?? 0, path.Days);
        }
        return columns;
    }

    private ForwardPlan? Review(Objective goal, Post post, List<AttackSource> sources,
        (int Land, int? Naval) march, (int Land, int? Naval) siege, AssaultPolicy policy, long required,
        Assault? direct, Func<List<AttackSource>> reinforcement)
    {
        var stop = post.Place;
        var target = goal.Place;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        long demand = AssaultEstimate.GarrisonDemand(target) * policy.DemandPercent / 100;
        var columns = StageColumns(target, sources, demand, required, siege, direct, out int? directDays);
        long troops = columns.Sum(c => (long)c.Soldiers);
        if (troops > post.Room || columns.Count == 0) return null;
        var main = columns.MaxBy(c => c.Soldiers);
        var lead = main.Source.Origin;
        var formation = forces.Rules.Formations[siege.Land];
        if (formation.SoldierCapacity < main.Soldiers || formation.RequiredTacticId is int tactic &&
            !selection.HasTactic(lead.Officers, tactic)) return null;
        var enter = new MilitaryOrder(MilitaryOrderKind.Return, null, stop.Id);
        long funds = columns.Count * (formations.DeploymentCost(march) + formations.DeploymentCost(siege));
        if (funds > forces.OffensiveFunds) return null;

        int first = 0;
        long morale = 0, daily = 0;
        var remaining = new Dictionary<int, uint>();
        foreach (var (source, soldiers) in columns)
        {
            var origin = source.Origin;
            var home = origin.Place;
            if (navigation.RouteFrom(home, march.Land, march.Naval, enter, forces.Policies(true), soldiers) is not
                { Obstacle: false, HostileBuilding: false, HostileRegion: false } move ||
                risks.AssessMarch(home, stop.Id, move, march.Land, march.Naval, soldiers,
                    forces.Ability(origin.Officers[0]).Leadership, entering: true) is not null) return null;
            first = Math.Max(first, move.Days);
            morale += (long)home.Morale * soldiers;
            uint garrison = remaining.GetValueOrDefault(home.Id, home.Soldiers);
            daily += FoodSupplyForecast.DeploymentExpenditure(garrison, soldiers, 1, home.Wounded, home.ConsumesFood);
            remaining[home.Id] = garrison - soldiers;
        }
        if (navigation.RouteFrom(stop, siege.Land, siege.Naval, attack, forces.Policies(), main.Soldiers) is not
            { HostileBuilding: false, Obstacle: false, EndsOnWater: false } route ||
            risks.AssessMarch(stop, target.Id, route, siege.Land, siege.Naval, main.Soldiers,
                forces.Ability(main.Source.Origin.Officers[0]).Leadership) is not null) return null;

        int start = (int)(morale / troops);
        // Only other sources that can attack in the same window after the next
        // order phase can close a deficit. They stay at home until re-evaluation.
        long credit = approaches.MarchCredit(stop, target, troops, route.Days, goal.Directed);
        var opening = new AssaultOpening(orders.Limit, forces.OffensiveFunds - funds)
        {
            Earliest = route.Days, Latest = route.Days, Strength = credit, Daily = daily
        };
        opening.Slots -= columns.Count;
        if (credit < required && opening.Slots > 0)
        {
            foreach (var ally in reinforcement())
            {
                if (opening.Slots == 0 || opening.Strength >= required) break;
                var origin = ally.Origin;
                if (origin.Place.Id == stop.Id || columns.Any(c => c.Source.Origin.Place.Id == origin.Place.Id) ||
                    !opening.Fits(ally.Days)) continue;
                var support = formations.CommandStrength(origin.Place, origin.Officers, origin.Formations,
                    opening.Slots, opening.Money, Math.Min(origin.Potential, required - opening.Strength));
                long amount = Math.Min(origin.Potential, support.First);
                if (amount < MinimumAttack(origin.Place)) continue;
                opening.Add(origin.Place, support, amount, ally.Days,
                    approaches.MarchCredit(origin.Place, target, amount, ally.Days, goal.Directed));
            }
        }
        int days = Arrival(start, troops, stop, first, opening.Latest).Days;
        if (directDays is int eta && !WorthStaging(start, troops, stop, eta, first, opening.Latest)) return null;
        var cost = new CampaignCost(forces.OffensiveFunds - opening.Money, opening.Daily, days + ReinforcementWindow);
        if (opening.Strength < required || !cost.Covered(forces.Economy.Budget())) return null;
        return new(stop, columns, [.. opening.Helpers], troops + opening.Soldiers, days, directDays);
    }

    // Keep a viable local assault separate. Combining its sources with the rear
    // again would let the wave selector replace it with the slowest column.
    internal Assault? LocalAttack(Assault direct, ForwardPlan plan, AssaultPlanner assaults)
    {
        var target = direct.Target;
        long required = direct.Need.Total;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        var speed = forces.Rules.Formations[forces.Policy.Formations[AiFormationRole.March]].MovementBudget;
        foreach (var source in direct.Sources.OrderBy(s => s.Days))
        {
            var origin = source.Origin;
            if (source.Risk is not null || source.Waypoint is not null || origin.Potential < required ||
                source.Days > plan.Days || plan.Columns.Any(c => c.Source.Origin.Place.Id == origin.Place.Id) ||
                Siege(origin, target, speed) is not { } siege) continue;
            uint troops = (uint)Math.Min(origin.Potential, forces.Capacity(origin.Officers[0]));
            if (navigation.RouteFrom(origin.Place, siege.Land, siege.Naval, attack, forces.Policies(), troops) is not
                { HostileBuilding: false, Obstacle: false, EndsOnWater: false } solo || solo.Days > plan.Days ||
                risks.AssessMarch(origin.Place, target.Id, solo, siege.Land, siege.Naval, troops,
                    forces.Ability(origin.Officers[0]).Leadership) is not null) continue;
            if (assaults.Plan(target, origin, direct.Directed, direct.Policy,
                [new(origin, solo.Days, null)]) is { } local) return local;
        }
        return null;
    }

    internal bool Launch(ForwardPlan plan)
    {
        if (plan.Columns.Count > orders.Remaining) return false;
        var batch = orders.PrepareDeployments();
        var prepared = new List<PreparedDeployment>();
        var used = new HashSet<int>();
        var enter = new MilitaryOrder(MilitaryOrderKind.Return, null, plan.Stop.Id);
        int staff = forces.People(plan.Stop.Id).Length;
        long money = forces.OffensiveFunds;
        for (int i = 0; i < plan.Columns.Count; i++)
        {
            var (source, soldiers) = plan.Columns[i];
            var origin = source.Origin;
            int later = plan.Columns.Skip(i + 1).Count(c => c.Source == source);
            var members = selection.AttackPeople(origin.Officers.Where(p => !used.Contains(p.Id)).ToArray(),
                false, later, coordinated: true);
            if (members.Length == 0 || formations.PlanSortie(origin.Place, members, soldiers, enter, plan.Stop, null,
                false, true, 0, money) is not { } move || move.Command.Soldiers != soldiers ||
                batch.TryPrepare(move.Command, out var ready) != CommandRejection.None) return false;
            prepared.Add(ready!);
            used.UnionWith(move.Command.OfficerIds);
            money -= formations.Cost(move.Command);
            staff += members.Length;
        }
        if (staff <= prepared.Count) return false;
        foreach (var ready in prepared)
        {
            long sequence = forces.World.Simulation.NextSequence;
            var command = ready.Command with { CommandId = SimulationIdentity.Command(sequence, forces.Owner), Sequence = sequence };
            if (!orders.More || !orders.Send(command, ready)) break;
        }
        return true;
    }

    private static int NextTurn(int days) => (int)Math.Min(int.MaxValue, Math.Max(1, (days + 9L) / 10) * 10);
    private static int Loss(int days) => (days + 1) / 2;

    private static (int Days, int Morale) Arrival(int morale, long troops, SettlementState stop, int first, int last)
    {
        int merged = (int)((troops * (morale - Loss(first)) + (long)stop.Soldiers * stop.Morale) / (troops + stop.Soldiers));
        int departure = NextTurn(first);
        if (merged < AttackMorale)
        {
            departure += ReinforcementWindow;
            merged = AttackMorale;
        }
        return (departure + last, merged - Loss(last));
    }

    internal static bool WorthStaging(int morale, long troops, SettlementState stop, int direct, int first, int last)
    {
        (int DaysSaved, int MoraleSaved) Compare(int delay)
        {
            var staged = Arrival(morale, troops, stop, first + delay, last + delay);
            return (direct + delay - staged.Days, staged.Morale - (morale - Loss(direct + delay)));
        }

        var normal = Compare(0);
        if (normal.DaysSaved < 0 || normal.MoraleSaved < 0 ||
            normal.DaysSaved < ReinforcementWindow && normal.MoraleSaved < 10) return false;
        var late = Compare(2);
        return late.DaysSaved > -ReinforcementWindow && late.MoraleSaved >= 0;
    }
}
