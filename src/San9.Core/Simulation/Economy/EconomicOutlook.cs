using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record ResourceOutlook(long Balance, long Expenditure, long Income, long Forecast)
{
    public bool Sufficient => Balance >= Expenditure;
}
public sealed record EconomicOutlook(ResourceOutlook Money, ResourceOutlook Food)
{
    public static int DaysUntilRevenue(GameClock clock, GameClock started)
    {
        int days = 90 - ((clock.Month - 1) * 30 + clock.Day - 1) % 90;
        return clock.DayNumber - started.DayNumber + days < 30 ? days + 90 : days;
    }

    /// <summary>Static current-state estimate to the next quarterly revenue / July harvest.
    /// Each account retains its own capacity and shortage floor. No simulation or RNG is advanced.</summary>
    public static EconomicOutlook Read(WorldSnapshot world, IReadOnlyDictionary<int, int> salaries, int forceId,
        CompanionSettings companion, int? corpsId = null)
    {
        if (corpsId is int id && !world.Corps.Any(c => c.Id == id && c.OwnerId == forceId))
            throw new ArgumentOutOfRangeException(nameof(corpsId));
        List<ResourceOutlook> money = [], food = [];
        foreach (var corps in world.Corps)
        {
            if (corps.OwnerId != forceId || corpsId is int selected && corps.Id != selected) continue;
            var account = EconomicAccount.Read(world, corps, companion, salaries);
            money.Add(Project(account.Money, account.SalaryDemand, account.Revenue, account.ReplacementFunds));
            food.Add(FoodSupplyForecast.Evaluate(account.Food));
        }
        if (money.Count == 0) throw new InvalidOperationException("Unknown force.");
        return new(Sum(money), Sum(food));
    }
    private static ResourceOutlook Project(long balance, long costs, long income, long? replacement)
    {
        long remaining = Math.Max(0, balance - costs);
        return replacement is long target ? new(balance, costs, target - remaining, target) :
            new(balance, costs, income, TreasuryRules.Project(remaining, income));
    }
    private static ResourceOutlook Sum(IEnumerable<ResourceOutlook> values) => new(values.Sum(v=>v.Balance), values.Sum(v=>v.Expenditure), values.Sum(v=>v.Income), values.Sum(v=>v.Forecast));
}
