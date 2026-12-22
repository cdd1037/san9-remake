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

internal sealed record ForwardPlan(SettlementState Target, SettlementState Stop, List<Allocation> Columns, int[] Partners,
    long Soldiers, int Days, int? DirectDays, FormationPlan Main, int LocalTeams);

// Forecast both legs without drawing companions or issuing either order. Only the
// winning proposal gets a deployment batch, and that batch ends at the friendly post.
internal sealed class ForwardPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    MarchRiskEvaluator risks, BattlefieldAssessment battlefield, AssaultEstimate estimates,
    FormationPlanner formations, MarchApproach approaches)
{
    internal IEnumerable<Post> Stops(Objective goal, Reserves reserves, CampaignTurn turn)
    {
        if (goal.Place is not { Kind: SettlementKind.City, OwnerId: not null, Soldiers: > 0 } ||
            goal.Committed > 0 || forces.March is null ||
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

    private (FormationPlan? Plan, AssaultPower Power) Siege(AttackOrigin origin, SettlementState target,
        int speed, uint soldiers, int later = 0) =>
        formations.Options.PreviewSiege(TeamSelection.Draft(origin.Officers, later), origin.Place, target,
            forces.OffensiveFunds, soldiers, speed);

    internal ForwardPlan? Best(Objective goal, Post[] stops, Reserves reserves, Assault? direct, AiGroup group)
    {
        if (stops.Length == 0 || direct?.Need.Support.Total > 0 ||
            direct is null && battlefield.HasAssault(goal.Place, int.MaxValue)) return null;
        var target = goal.Place;
        if (forces.March is not { } pair || !forces.CanSelect(forces.Force, pair)) return null;
        var fast = forces.Rules.Formations[pair.Land];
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

        long baseline = target.Soldiers * (long)policy.DemandPercent / 100;
        var preview = donors.OrderByDescending(o => o.Potential)
            .Select(o => Siege(o, target, fast.MovementBudget, estimates.ColumnSize(new(o, 0, null), baseline)))
            .FirstOrDefault(p => p.Plan is not null);
        if (preview.Plan?.Pair is not { } siege) return null;
        long demand = preview.Power.GarrisonDemand(target.Soldiers) * policy.DemandPercent / 100;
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
            // The main column can use a different engine after allocation.
            long lower = sources.Count == 0 ? long.MaxValue : (long)NextTurn(sources.Min(s => s.Days)) +
                navigation.TravelEstimate(stop, target, pair);
            return (post, sources, lower);
        }).OrderBy(c => c.lower).ThenBy(c => c.post.Place.Id);
        foreach (var (post, sources, lower) in candidates)
        {
            if (lower > (best?.Days ?? int.MaxValue)) break;
            if (sources.Count == 0) continue;
            // Keep a departure for the incoming siege engine. A small local
            // column can displace a larger one, so retain the all-remote option.
            var opening = new AssaultOpening(orders.Limit, forces.OffensiveFunds);
            if (opening.Slots > 1 && available.Any(o => o.Place.Id == post.Place.Id) &&
                Partners().FirstOrDefault(s => s.Origin.Place.Id == post.Place.Id) is { } local)
                Support(goal, opening, local, opening.Slots - 1, Math.Max(demand, required));
            if (opening.Strength >= Math.Max(demand, required)) continue;
            bool usesLocal = opening.Soldiers > 0;
            var plan = Review(goal, post, sources, pair, demand, required, direct, Partners, opening);
            if (plan is null && usesLocal)
                plan = Review(goal, post, sources, pair, demand, required, direct, Partners,
                    new(orders.Limit, forces.OffensiveFunds));
            if (plan is null) continue;
            if (best is null || plan.Days < best.Days) best = plan;
        }
        return best is null || need.TooLate(best.Days, goal.Directed) ? null : best;
    }

    private void Support(Objective goal, AssaultOpening opening, AttackSource ally, int slots, long missing)
    {
        var origin = ally.Origin;
        var support = formations.CommandStrength(origin.Place, origin.Officers, origin.Formations,
            slots, opening.Money, Math.Min(origin.Potential, missing));
        long amount = Math.Min(origin.Potential, support.First);
        if (amount < MinimumAttack(origin.Place)) return;
        opening.Add(origin.Place, support, amount, ally.Days,
            approaches.MarchCredit(origin.Place, goal.Place, amount, ally.Days, goal.Directed));
    }

    private ForwardPlan? Review(Objective goal, Post post, List<AttackSource> sources,
        (int Land, int? Naval) march, long demand, long required, Assault? direct, Func<List<AttackSource>> reinforcement,
        AssaultOpening opening)
    {
        var stop = post.Place;
        var target = goal.Place;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        int localTeams = orders.Limit - opening.Slots;
        var columns = estimates.Allocate(target, sources, demand - opening.Strength, required - opening.Strength);
        if (columns.Count > opening.Slots) columns.RemoveRange(opening.Slots, columns.Count - opening.Slots);
        int speed = forces.Rules.Formations[march.Land].MovementBudget;
        int? directDays = null;
        FormationPlan? engine = null;
        uint main = 0;
        // Check the first real column from each donor, with the same future commanders
        // held back as at departure. A change of engine changes both travel estimates.
        foreach (var group in columns.GroupBy(c => c.Source))
        {
            var origin = group.Key.Origin;
            uint amount = group.First().Soldiers;
            var candidate = Siege(origin, target, speed, amount, group.Count() - 1).Plan;
            if (candidate is null) continue;
            if (direct is not null && direct.Sources.Any(s => s.Origin.Place.Id == origin.Place.Id) &&
                navigation.RouteFrom(origin.Place, candidate.Pair.Land, candidate.Pair.Naval, attack, forces.CombatPolicies, amount)
                    is { HostileBuilding: false, Obstacle: false, EndsOnWater: false } path)
            {
                if (path.Days < 3 * ReinforcementWindow)
                {
                    columns.RemoveAll(c => c.Source == group.Key);
                    continue;
                }
                directDays = Math.Max(directDays ?? 0, path.Days);
            }
            if (amount > main) (main, engine) = (amount, candidate);
        }
        long troops = columns.Sum(c => (long)c.Soldiers);
        if (troops > post.Room || engine is null) return null;
        var siege = engine.Pair;
        var enter = new MilitaryOrder(MilitaryOrderKind.Return, null, stop.Id);
        long funds = columns.Count * (formations.DeploymentCost(march) + formations.DeploymentCost(siege));
        if (funds > opening.Money) return null;

        int first = 0;
        long morale = 0;
        var budget = new DepartureBudget(0);
        foreach (var (source, soldiers) in columns)
        {
            var origin = source.Origin;
            var home = origin.Place;
            if (navigation.RouteFrom(home, march.Land, march.Naval, enter, MarchPolicies, soldiers) is not
                { Obstacle: false, HostileBuilding: false, HostileRegion: false } move ||
                risks.AssessMarch(home, stop.Id, move, march.Land, march.Naval, soldiers,
                    forces.Ability(origin.Officers[0]).Leadership, entering: true) is not null) return null;
            first = Math.Max(first, move.Days);
            morale += (long)home.Morale * soldiers;
            budget.Add(home, soldiers, 1);
        }
        if (navigation.RouteFrom(stop, siege.Land, siege.Naval, attack, forces.CombatPolicies, main) is not
            { HostileBuilding: false, Obstacle: false, EndsOnWater: false } route ||
            risks.AssessMarch(stop, target.Id, route, siege.Land, siege.Naval, main,
                forces.Ability(engine.Members[0]).Leadership) is not null) return null;

        int start = (int)(morale / troops);
        // Partners stay at home until the campaign schedules their departures.
        opening.Latest = Math.Max(opening.Latest, route.Days);
        opening.Strength += approaches.MarchCredit(stop, target, troops, route.Days, goal.Directed);
        opening.Daily += budget.Cost.Daily;
        opening.Money -= funds;
        opening.Slots -= columns.Count;
        if (opening.Strength < required && opening.Slots > 0)
        {
            foreach (var ally in reinforcement())
            {
                if (opening.Slots == 0 || opening.Strength >= required) break;
                var origin = ally.Origin;
                if (origin.Place.Id == stop.Id || columns.Any(c => c.Source.Origin.Place.Id == origin.Place.Id)) continue;
                Support(goal, opening, ally, opening.Slots, required - opening.Strength);
            }
        }
        int days = Arrival(start, troops, stop, first, opening.Latest).Days;
        if (directDays is int eta && !WorthStaging(start, troops, stop, eta, first, opening.Latest)) return null;
        var cost = new CampaignCost(forces.OffensiveFunds - opening.Money, opening.Daily, days + ReinforcementWindow);
        if (opening.Strength < required || !cost.Covered(forces.Economy.Budget())) return null;
        return new(target, stop, columns, [.. opening.Helpers.Where(id => id != stop.Id)],
            troops + opening.Soldiers, days, directDays, engine, localTeams);
    }

    // Keep a viable local assault separate. Combining its sources with the rear
    // again would let the wave selector replace it with the slowest column.
    internal Assault? LocalAttack(Assault direct, ForwardPlan plan, AssaultPlanner assaults)
    {
        var target = direct.Target;
        long required = direct.Need.Total;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        var speed = forces.Rules.Formations[forces.March!.Value.Land].MovementBudget;
        foreach (var source in direct.Sources.OrderBy(s => s.Days))
        {
            var origin = source.Origin;
            if (source.Risk is not null || source.Waypoint is not null || origin.Potential < required ||
                source.Days > plan.Days || plan.Columns.Any(c => c.Source.Origin.Place.Id == origin.Place.Id)) continue;
            uint troops = (uint)Math.Min(origin.Potential, forces.Capacity(origin.Officers[0]));
            if (Siege(origin, target, speed, troops).Plan?.Pair is not { } siege) continue;
            if (navigation.RouteFrom(origin.Place, siege.Land, siege.Naval, attack, forces.CombatPolicies, troops) is not
                { HostileBuilding: false, Obstacle: false, EndsOnWater: false } solo || solo.Days > plan.Days ||
                risks.AssessMarch(origin.Place, target.Id, solo, siege.Land, siege.Naval, troops,
                    forces.Ability(origin.Officers[0]).Leadership) is not null) continue;
            if (assaults.Plan(target, direct.Directed, direct.Policy,
                [new(origin, solo.Days, null)]) is { } local) return local;
        }
        return null;
    }

    internal List<PreparedDeployment>? Prepare(ForwardPlan plan)
    {
        if (plan.Columns.Count > orders.Remaining) return null;
        var batch = orders.PrepareDeployments();
        var prepared = new List<PreparedDeployment>();
        int staff = forces.People(plan.Stop.Id).Length;
        long money = forces.OffensiveFunds;
        for (int i = 0; i < plan.Columns.Count; i++)
        {
            var (source, soldiers) = plan.Columns[i];
            var origin = source.Origin;
            int later = plan.Columns.Skip(i + 1).Count(c => c.Source == source);
            var draft = TeamSelection.Draft(origin.Officers.Where(p => !batch.IsOfficerReserved(p.Id)).ToArray(), future: later);
            if (draft.Members.Length == 0 || forces.March is not { } march) return null;
            var members = draft.Members[0].Id == plan.Main.Members[0].Id ? plan.Main.Members :
                formations.Options.StagingCrew(draft, origin.Place, plan.Target, money, soldiers, march);
            if (members is null || formations.PlanReturn(origin.Place, plan.Stop, members, soldiers, money: money) is not
                { Route.HostileRegion: false } move || move.Soldiers != soldiers) return null;
            var command = formations.ReturnCommand(move);
            if (batch.TryPrepare(command, out var ready) != CommandRejection.None) return null;
            prepared.Add(ready!);
            money -= formations.Cost(command);
            staff += members.Length;
        }
        return staff > prepared.Count + plan.LocalTeams ? prepared : null;
    }

    private static int NextTurn(int days) => (int)Math.Min(int.MaxValue, Math.Max(1, (days + 9L) / 10) * 10);

    private static (int Days, int Morale) Arrival(int morale, long troops, SettlementState stop, int first, int last)
    {
        int merged = (int)((troops * (morale - MarchMoraleLoss(first)) + (long)stop.Soldiers * stop.Morale) / (troops + stop.Soldiers));
        int departure = NextTurn(first);
        if (merged < AttackMorale)
        {
            departure += ReinforcementWindow;
            merged = AttackMorale;
        }
        return (departure + last, merged - MarchMoraleLoss(last));
    }

    internal static bool WorthStaging(int morale, long troops, SettlementState stop, int direct, int first, int last)
    {
        (int DaysSaved, int MoraleSaved) Compare(int delay)
        {
            var staged = Arrival(morale, troops, stop, first + delay, last + delay);
            return (direct + delay - staged.Days, staged.Morale - (morale - MarchMoraleLoss(direct + delay)));
        }

        var normal = Compare(0);
        if (normal.DaysSaved < 0 || normal.MoraleSaved < 0 ||
            normal.DaysSaved < ReinforcementWindow && normal.MoraleSaved < 10) return false;
        var late = Compare(2);
        return late.DaysSaved > -ReinforcementWindow && late.MoraleSaved >= 0;
    }
}
