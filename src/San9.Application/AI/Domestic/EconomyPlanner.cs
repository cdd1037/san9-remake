using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Domestic;

internal sealed record FoodTradePlan(FoodTradeDirection Direction, uint FoodAmount);

internal static class EconomyPlanner
{
    internal static FoodTradePlan? TradeAmount(DomesticInputs input, int rate, uint buyLimit, uint sellLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rate, 1);
        long money = input.Money, food = input.Food, cashReserve = input.SalaryDemand + 2000,
            foodReserve = 3 * input.RationDemand / 2 + 10000;
        long quantity;
        if (food < foodReserve && money > cashReserve)
        {
            quantity = Math.Min(rate * (money - cashReserve), buyLimit) / 500 * 500;
            if (quantity >= 3000 && (money - quantity / rate > cashReserve || food + quantity < foodReserve))
                return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        else if (money < cashReserve && food > foodReserve)
        {
            quantity = Math.Min(food - foodReserve, sellLimit) / 500 * 500;
            if (quantity >= 3000 && (money + quantity / rate < cashReserve || food - quantity > foodReserve))
                return new(FoodTradeDirection.Sell, (uint)quantity);
        }
        // A small purchase still matters when regular rations cannot last to harvest.
        // Keep payroll intact and never assume another merchant will appear.
        if (food < input.RationDemand && money > input.SalaryDemand)
        {
            quantity = Math.Min(input.RationDemand - food, Math.Min(buyLimit, rate * (money - input.SalaryDemand)));
            if (quantity > 0) return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        if (food == 0 && money >= 100)
        {
            quantity = (long)((Int128)money * input.RationDemand / Math.Max(1, input.SalaryDemand + input.RationDemand / rate));
            quantity = Math.Min(quantity, buyLimit);
            if (quantity > 0) return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        if (money == 0 && food >= 100)
        {
            quantity = (long)((Int128)input.SalaryDemand * food / Math.Max(1, input.SalaryDemand + input.RationDemand / rate));
            quantity = Math.Min(quantity, sellLimit);
            if (quantity > 0) return new(FoodTradeDirection.Sell, (uint)quantity);
        }
        return null;
    }

    private readonly record struct Offer(ImmutableArray<int> Team, FoodTradePlan? Plan, long Covered, int Reserved)
    {
        internal bool Improves(Offer current) => Plan is not null && (current.Plan is null ||
            Covered > current.Covered || Covered == current.Covered && Reserved < current.Reserved);
    }

    internal static AiWorkReport Trade(int corpsId, int attempts, Func<DomesticInputs> capture,
        Func<WorldSnapshot> snapshot, Func<int, ImmutableArray<int>, FoodTradeDirection, FoodTradeQuote> quote,
        Func<int, ImmutableArray<int>, FoodTradePlan, bool> submit, IReadOnlySet<int>? reserved = null)
    {
        var initial = capture();
        var world = snapshot();
        var cities = world.Settlements.ToDictionary(s => s.Id);
        var sources = initial.Sites.Where(s => s.IsCity && cities[s.Settlement.Id].MerchantPresent && !cities[s.Settlement.Id].FoodTradeUsed &&
                !s.Settlement.OfficerIds.IsEmpty)
            .OrderBy(s => s.HasFrontierInCity).ToList();
        bool emergency = initial.Food < initial.RationDemand &&
            !sources.Any(s => s.Settlement.OfficerIds.Any(p => initial.Abilities[p].Politics >= 35));
        bool conflict = reserved is { Count: > 0 } && sources.Any(s => s.Settlement.OfficerIds.Any(reserved.Contains));
        int used = 0, submitted = 0, empty = 0, rejected = 0;
        AiWorkReport Report(AiWorkEnd end) => new(corpsId, AiWork.Trade, end, used, submitted) { EmptyPlans = empty, Rejected = rejected };
        if (sources.Count == 0) return Report(AiWorkEnd.NoCandidates);
        while (sources.Count > 0)
        {
            if (used == attempts) return Report(AiWorkEnd.AttemptsExhausted);
            var current = capture();
            int rate = snapshot().Simulation.FoodExchangeRate;
            long foodGap = Math.Max(0, current.RationDemand - current.Food);
            long payrollGap = Math.Max(0, current.SalaryDemand - current.Money);
            if (conflict && foodGap == 0 && payrollGap == 0) return Report(AiWorkEnd.Completed);

            Offer Quote(int id, ImmutableArray<int> team, int borrowed)
            {
                if (team.IsEmpty) return default;
                var buy = quote(id, team, FoodTradeDirection.Buy);
                var sell = quote(id, team, FoodTradeDirection.Sell);
                var plan = TradeAmount(current, rate, buy.Available ? buy.MaximumFoodAmount : 0,
                    sell.Available ? sell.MaximumFoodAmount : 0);
                if (plan is null) return default;
                long covered = plan.Direction == FoodTradeDirection.Buy ? Math.Min(foodGap, plan.FoodAmount) :
                    Math.Min(payrollGap, plan.FoodAmount / rate) * rate;
                return borrowed > 0 && covered == 0 ? default : new(team, plan, covered, borrowed);
            }

            Offer Consider(int id)
            {
                if (current.Sites.FirstOrDefault(s => s.Settlement.Id == id) is not { } site) return default;
                var candidates = site.Settlement.OfficerIds
                    .Where(p => emergency && foodGap > 0 || current.Abilities[p].Politics >= 35)
                    .OrderByDescending(p => DomesticWork.Adjusted(current.Abilities[p], DomesticActivity.Commerce)).ToArray();
                var full = candidates.Take(5).ToImmutableArray();
                if (!conflict || !full.Any(reserved!.Contains)) return Quote(id, full, 0);
                // For each smaller number of borrowed officers, fill the
                // remaining places with the best free traders. At most five alternatives.
                var crew = full.Where(reserved.Contains).ToArray();
                var free = candidates.Where(p => !reserved.Contains(p)).Take(5).ToArray();
                var best = Quote(id, full, crew.Length);
                for (int count = 0; count < crew.Length; count++)
                {
                    var offer = Quote(id, [.. free.Take(5 - count), .. crew.Take(count)], count);
                    if (offer.Improves(best)) best = offer;
                }
                return best;
            }

            // Keep ordinary source order on ties. Only an actual conflict calls
            // for comparing quotes across cities before spending a trade attempt.
            int selected = 0;
            var best = Consider(sources[0].Settlement.Id);
            if (conflict)
                for (int i = 1; i < sources.Count; i++)
                {
                    var offer = Consider(sources[i].Settlement.Id);
                    if (offer.Improves(best)) (selected, best) = (i, offer);
                }
            int id = sources[selected].Settlement.Id;
            sources.RemoveAt(selected);
            used++; // Empty plans and public refusals also consume the selected source.
            if (best.Plan is null) empty++;
            else if (submit(id, best.Team, best.Plan)) submitted++;
            else rejected++;
        }
        return Report(AiWorkEnd.Completed);
    }

    internal static AiWorkReport Residual(int corpsId, bool barbarian, int attempts,
        Func<DomesticInputs> capture, Func<WorldSnapshot> snapshot,
        Func<DevelopmentCommand, bool>? train, Func<int, int, bool>? search,
        Func<int, DomesticSettlementObservation?> observe)
    {
        var sources = capture().Sites.Where(s => !s.Settlement.OfficerIds.IsEmpty).Select(s => s.Settlement.Id).ToArray();
        int used = 0, trained = 0, searched = 0, empty = 0, rejected = 0;
        AiWorkReport Report(AiWorkEnd end) => new(corpsId, AiWork.Residual, end, used, trained + searched)
            { SubmittedTraining = trained, SubmittedSearch = searched, EmptyPlans = empty, Rejected = rejected };
        static bool NeedsTraining(DomesticSettlementObservation? city) => city is { Soldiers: > 0, Morale: < 100 } &&
            !city.UnavailableActivities.Contains(DomesticActivity.Train);
        foreach (int source in sources)
        {
            if (used >= attempts) return Report(AiWorkEnd.AttemptsExhausted);
            var current = capture();
            var site = current.Sites.FirstOrDefault(s => s.Settlement.Id == source);
            if (site is null || site.Settlement.OfficerIds.IsEmpty)
                continue;
            var city = site.Settlement;
            bool canTrain = train is not null && NeedsTraining(city);
            var people = city.OfficerIds.OrderByDescending(id => current.Abilities[id].War).ToArray();
            int present = snapshot().Officers.Count(o => !o.IsDormant && o.OwnerId == current.ForceId && o.IsServing && o.UnitId is null && o.SettlementId == source);
            if (people.Length == present && !canTrain)
                people = people.OrderByDescending(id => DomesticWork.Adjusted(current.Abilities[id], DomesticActivity.Recruit)).Skip(1).ToArray();
            if (people.Length == 0)
                continue;
            int cursor = 0;
            while (cursor < people.Length)
            {
                if (used >= attempts) return Report(AiWorkEnd.AttemptsExhausted);
                if (train is not null && NeedsTraining(observe(source)))
                {
                    used++;
                    var crew = people.Skip(cursor).Take(5).ToImmutableArray();
                    cursor += crew.Length;
                    if (train(new(current.ForceId, source, crew, DomesticActivity.Train))) trained++;
                    else rejected++;
                }
                else if (barbarian) { used++; empty++; break; }
                else if (search is null) break;
                else
                {
                    used++;
                    int id = people[cursor++];
                    if (search(id, source)) searched++;
                    else rejected++;
                }
            }
        }
        return Report(sources.Length == 0 ? AiWorkEnd.NoCandidates : AiWorkEnd.Completed);
    }
}
