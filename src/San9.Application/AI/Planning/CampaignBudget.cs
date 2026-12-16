using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Planning;

// One proposal's extra cost above the currently accepted orders. Independent
// fronts share the treasury and provision for the longer of their journeys.
internal readonly record struct CampaignCost(long Funds, long Daily, int Days, int Orders = 1, long Upkeep = 0)
{
    internal CampaignCost Together(CampaignCost other) =>
        new(Funds + other.Funds, Daily + other.Daily, Math.Max(Days, other.Days), Orders + other.Orders,
            Upkeep + other.Upkeep);

    internal bool Covered(EconomicAccount account, int duration = 1) =>
        Funds <= account.Spendable && (Upkeep == 0 || Upkeep <= account.RecruitmentRations()) &&
        account.Forecast(Funds, Daily + Upkeep, duration * Days).Covered;
}

internal static class CampaignBudget
{
    internal readonly record struct LowPoint(long Balance, int Day);
    internal readonly record struct Outlook(LowPoint Funds, LowPoint Provisions)
    {
        internal bool Covered => Funds.Balance >= 0 && Provisions.Balance >= 0;
    }

    // Recruits keep eating after a campaign. A harvest ten days away can
    // cover the current garrison yet still leave the new one unsustainable.
    internal static long RecruitmentRations(this EconomicAccount account)
    {
        var food = account.Food;
        int days = account.HarvestDay;
        long daily = food.Balance / days;
        if (days < 360)
        {
            long remaining = food.Balance - account.RationDemand;
            if (remaining < 0) return -1;
            long stock = food.ReplacementSupply ?? TreasuryRules.Project(remaining, food.Harvest);
            daily = Math.Min(daily, food.ReplacementSupply is null
                ? (account.RationDemand + stock) / 360 : stock / (360 - days));
        }
        return daily - food.DailyConsumption;
    }

    // Check only the ends of spending periods. Future income cannot pay
    // a shortfall on the day when rations or salaries fall due.
    internal static Outlook Forecast(this EconomicAccount account, long expense, long extraDaily, int days)
    {
        var food = account.Food;
        var funds = Minimum(account.Money - expense, account.Payroll, 10, (food.Clock.Day - 1) % 10,
            account.RevenueDay, 90, account.Revenue, account.ReplacementFunds, days);
        var provisions = Minimum(food.Balance, food.DailyConsumption + extraDaily, 1, 0,
            account.HarvestDay, 360, food.Harvest, food.ReplacementSupply, days);
        return new(funds, provisions);
    }

    private static LowPoint Minimum(long balance, long cost, int interval, int offset, int incomeDay,
        int period, long income, long? replacement, int days)
    {
        var low = new LowPoint(balance, 0);
        int paid = 0;
        while (true)
        {
            int day = Math.Min(days, incomeDay);
            int payments = (day + offset) / interval;
            balance -= (payments - paid) * cost;
            if (balance < low.Balance) low = new(balance, payments * interval - offset);
            if (day == days || balance < 0) return low;
            paid = payments;
            balance = replacement ?? TreasuryRules.Project(balance, income);
            incomeDay += period;
        }
    }
}
