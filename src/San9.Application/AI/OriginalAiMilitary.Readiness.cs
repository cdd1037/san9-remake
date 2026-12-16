using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private long DeploymentCost((int Land, int? Naval) pair) => (long)rules.Formations[pair.Land].DeploymentCost +
        (pair.Naval is int ship ? rules.Formations[ship].DeploymentCost : 0);

    // Depth is available for the strength comparison only. The second wave has
    // its own commanders and cannot make an inadequate opening attack viable.
    private readonly record struct StrengthEstimate(long First, long Depth, int Teams, long Cost);

    private StrengthEstimate CommandStrength(SettlementState home, OfficerState[] officers,
        (int Land, int? Naval) pair, int slots, long money, long requested = long.MaxValue, bool followUp = false)
    {
        long cost = DeploymentCost(pair);
        uint capacity = rules.Formations[pair.Land].SoldierCapacity;
        if (pair.Naval is int ship) capacity = Math.Min(capacity, rules.Formations[ship].SoldierCapacity);
        int first = Math.Min(MaximumWaveSize, slots);
        int count = Math.Min(officers.Length - 1, followUp ? first * 2 : first);
        int interval = followUp && content.OriginalAi.WorkRules.TryGetValue(OriginalAiWork.Attack, out var rule)
            ? Math.Max(ReinforcementWindow, rule.PeriodDays) : ReinforcementWindow;
        long wave = 0, later = 0, strength = 0, spent = 0;
        int teams = 0;
        for (int i = 0; i < count && strength < requested && money - spent >= cost; i++)
        {
            long soldiers = Math.Min(capacity, Capacity(officers[i]));
            if (soldiers < MinimumAttack(home)) break;
            if (i < first) wave += soldiers;
            else later += soldiers;
            strength = wave + TimelyStrength(later, interval);
            spent += cost;
            teams++;
        }
        return new(wave, strength, teams, spent);
    }

    // A future column has no deployment position yet. Share the terrain link with
    // target selection, but read live batteries and field units on every assessment.
    private (int Days, long Credit)? MusterApproach(AttackOrigin origin, MusterNeed need, long strength, long required)
    {
        var target = need.Goal.Place;
        var (land, ship) = origin.Formations;
        var commander = origin.Officers[0];
        uint soldiers = (uint)Math.Min(origin.Potential, Capacity(commander));
        var travel = rules.Travel(land, ship, soldiers);
        var link = Connection(origin.Place, target, travel);
        if (link.Status != RouteReachability.Reachable || travel.DailyBudget <= 0) return null;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        int days = (int)((link.Cost + travel.DailyBudget - 1) / travel.DailyBudget);
        var route = InspectRoute(Owner, order, link.Cells, days);
        required = Math.Max(1, required);
        if (route.Blocker is { } first)
        {
            if (!MayBypass(first, target)) return null;
        }
        else
        {
            var risk = AssessMarch(origin.Place, target.Id, route, land, ship, soldiers, Ability(commander).Leadership);
            long credit = MusterCredit(new(origin, days, risk), need, strength);
            if (credit >= required) return (days, credit);
            if (risk is null) return null;
        }

        // Only a rejected approach can benefit from finding a deployment
        // tile and comparing both sides of a strongpoint.
        if (Approach(origin, target, route.Blocker) is not { } other) return null;
        long delivered = MusterCredit(other, need, strength);
        return delivered >= required ? (other.Days, delivered) : null;
    }

    private OfficerState? TransferFor(SettlementState home, List<int> partners, Assemblies pool) =>
        OriginalAiStaffing.TransferTo(home, Corps.LeaderId, Geography, pool.Donors
            .Where(p => p.Place.Id != home.Id && !pool.Used.Contains(p.Place.Id) && !partners.Contains(p.Place.Id) &&
                p.Defends is null && p.Protected == 0).Select(p => (p.Place, People(p.Place.Id))), Capacity);

    private readonly record struct Supply(uint Recruit, long Cost, long ConvoyDaily, int Days);

    private (long Available, long Days) LocalRecruitment(Post post, long shortage, long money, long upkeep)
    {
        var home = post.Place;
        var account = Economy.Budget();
        if (!content.OriginalAi.RecruitmentEnabled || home.Kind != SettlementKind.City || home.DraftPopulation == 0 ||
            post.Present == 0 || home.Soldiers >= 500000 ||
            !OriginalDomesticWork.RecruitmentFunds(money, account.Food.Balance, account.RationDemand)) return default;
        var people = Observe(home).Officers.Where(p => !Travelers.Contains(p.Id))
            .Select(Ability).Where(a => a.Leadership >= 35)
            .OrderByDescending(a => OriginalDomesticWork.Adjusted(a, DomesticActivity.Recruit)).Take(5).ToArray();
        int batch = DomesticDevelopment.RecruitCount(home, (uint)money, people);
        if (batch == 0) return default;
        long amount = Math.Min(shortage, Math.Min(home.DraftPopulation, money * 10));
        if (home.ConsumesFood)
            amount = FoodSupplyForecast.SustainableRecruitment(home.Soldiers, home.Wounded, (uint)amount, 1,
                account.RecruitmentRations() - upkeep);
        if (amount == 0) return default;
        uint total = (uint)(home.Soldiers + amount);
        int morale = (int)((home.Soldiers * (long)home.Morale + amount * EconomyMath.RecruitMorale(Force.Trust)) / total);
        long rounds = (amount + batch - 1) / batch;
        if (morale < AttackMorale)
        {
            int gain = DomesticDevelopment.TrainingIncrement(total, morale, Force.Trust, people);
            rounds += (AttackMorale - morale + gain - 1) / gain;
        }
        return (amount, rounds * ReinforcementWindow);
    }

    private Supply? Replenish(Post post, long shortage, List<int> partners, Assemblies pool, long money)
    {
        if (shortage <= 0) return new Supply();
        var home = post.Place;
        var local = LocalRecruitment(post, shortage, money, pool.Upkeep);
        long expense = 0;
        int days = 0;
        long daily = 0;
        if (rules.TransportFormations is { } carrier)
        {
            var pair = (carrier.LandFormationId, carrier.NavalFormationId);
            var donors = pool.Donors.Where(p => p.Place.Id != home.Id && !pool.Used.Contains(p.Place.Id) &&
                    !partners.Contains(p.Place.Id) && p.Place.Soldiers > p.Hold())
                .Select(p => (Source: p, Days: TravelEstimate(p.Place, home, pair))).OrderBy(p => p.Days);
            foreach (var (donor, earliest) in donors)
            {
                if (local.Available >= shortage && earliest > local.Days) break;
                pool.Supplies ??= SupplyPosts();
                var origin = donor.Place;
                var source = pool.Supplies[origin.Id];
                long spare = Math.Min(source.Unreserved, origin.Soldiers - donor.Hold());
                if (spare <= 0 || source.Front && !Local(origin.Id, home.Id) ||
                    ConvoyOfficer(origin.Id, donor.CommanderId) is not { } officer) continue;
                // Do not plan an offensive around abandoning a friendly outpost.
                long amount = Math.Min(spare, shortage);
                uint load = (uint)Math.Min(amount, Math.Min(ConvoySize, Capacity(officer)));
                if (load == 0 || origin.Kind != SettlementKind.City && load == origin.Soldiers ||
                    Shipment(origin, home, officer, load) is not { } shipment || shipment.Contested ||
                    shipment.Soldiers < MinimumRoutineLoad && shipment.Days > 2 && !StationAt(source, pool.Supplies[home.Id], officer))
                    continue;
                int trips = (int)((amount + shipment.Soldiers - 1) / shipment.Soldiers);
                int arrival = shipment.Days + (trips - 1) * ReinforcementWindow;
                long cost = trips * shipment.Cost;
                if (expense + cost > money || local.Available >= shortage && arrival > local.Days) continue;
                expense += cost;
                days = Math.Max(days, arrival);
                daily += FoodSupplyForecast.DeploymentExpenditure(origin.Soldiers, shipment.Soldiers, 1, origin.Wounded,
                    origin.ConsumesFood);
                partners.Add(origin.Id);
                shortage -= amount;
                if (shortage == 0) return new(0, expense, daily, days);
            }
        }
        if (local.Available < shortage) return null;
        expense += (shortage + 9) / 10;
        return expense > money ? null : new((uint)shortage, expense, daily, Math.Max((int)local.Days, days));
    }
}
