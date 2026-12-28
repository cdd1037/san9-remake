using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Current recurring income and expenditure of one corps. Balances already
/// reflect accepted commands. This projection schedules no future orders.</summary>
public sealed record EconomicAccount(long Money, long Payroll, long Revenue, FoodSupplyInput Food, long? ReplacementFunds = null)
{
    public int RevenueDay => EconomicOutlook.DaysUntilRevenue(Food.Clock, Food.Started);
    public int HarvestDay => FoodSupplyForecast.DaysUntilHarvest(Food);
    public long SalaryDemand => Payroll * Paydays(Food.Clock, Food.Started);
    public static int Paydays(GameClock clock, GameClock started) =>
        (EconomicOutlook.DaysUntilRevenue(clock, started) + 9) / 10;
    public long RationDemand => Food.DailyConsumption * HarvestDay;
    public long Spendable => Math.Max(0, Money - SalaryDemand);

    public static EconomicAccount Capture(WorldSnapshot world, int accountId, IReadOnlyDictionary<int, int> salaries,
        CompanionSettings companion) => Read(world, world.Corps.Single(c => c.Id == accountId), companion, salaries);

    /// <summary>Resolve the same accounts as salary payment, including detached and traveling officers.</summary>
    public static IEnumerable<OfficerState> PaidOfficers(WorldSnapshot world, CorpsState account)
    {
        bool split = !account.IsRoot || world.Corps.Any(c => c.OwnerId == account.OwnerId && !c.IsRoot);
        WorldQuery? query = null;
        foreach (var officer in world.Officers)
            if (!officer.IsDormant && officer.IsServing && officer.OwnerId == account.OwnerId &&
                officer.Status != OfficerStatus.Ruler &&
                (!split || account.Includes(PersonnelLocations.Corps(query ??= new(world), officer))))
                yield return officer;
    }

    internal static EconomicAccount Read(WorldSnapshot world, CorpsState account, CompanionSettings companion,
        IReadOnlyDictionary<int, int>? salaries = null)
    {
        int owner = account.OwnerId;
        var force = world.Forces.Single(f => f.Id == owner && !f.IsDormant && !f.IsEliminated);
        var rates = EconomicIncomeRates.ForForce(world.Simulation, force, companion);
        // A single corps has no account split. In that case avoid building a
        // complete world index for every domestic or military order.
        bool split = !account.IsRoot || world.Corps.Any(c => c.OwnerId == owner && !c.IsRoot);
        WorldQuery? query = null;
        long payroll = 0, daily = 0, revenue = 0, harvest = 0;
        bool supplied = false;
        foreach (var place in world.Settlements)
        {
            if (place.IsDormant || place.IsDestroyed || place.OwnerId != owner || !account.Includes(place.CorpsId)) continue;
            if (place.ConsumesFood) daily += DailyRations.Garrison(place.Soldiers, place.Wounded);
            if (place.Kind != SettlementKind.City) continue;
            revenue += rates.Revenue(place);
            harvest += rates.Harvest(place);
            supplied = force.IsBarbarian;
        }
        foreach (var unit in world.Units)
            if (unit.OwnerId == owner && account.Includes(unit.CorpsId)) daily += DailyRations.Field(unit.Soldiers, unit.Wounded);
        foreach (var task in world.Simulation.Tasks)
            if (task.ForceId == owner && task.Reinforcements is { } convoy &&
                (!split || account.Includes(ReinforcementTransport.Corps(query ??= new(world), task))))
                daily += DailyRations.Field(convoy.Soldiers, convoy.Wounded);
        if (salaries is not null)
            foreach (var officer in PaidOfficers(world, account))
                payroll += officer.OfficeId is int office && salaries.TryGetValue(office, out int pay) ? pay : 1;
        long? replacement = supplied ? EconomyMath.BarbarianAnnualFood(SoldierTotals.Living(query ?? new(world), owner)) : null;
        return new(account.Treasury.Money, payroll, revenue,
            new(world.Clock, world.Simulation.Started, account.Treasury.Food, daily, harvest, replacement),
            supplied ? EconomyRulebook.BarbarianQuarterlyFunds : null);
    }
}
