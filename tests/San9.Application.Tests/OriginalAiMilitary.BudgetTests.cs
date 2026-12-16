using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData(6, 21, 110, 11, true)]
    [InlineData(6, 21, 109, 11, false)]
    [InlineData(6, 21, 110, 10, false)]
    [InlineData(6, 11, 110, 11, false)]
    public void JulyIncomeCannotPayAnEarlierShortfall(int month, int day, int food, int money, bool allowed)
    {
        var account = new EconomicAccount(money, 1, 1000, new(new(190, month, day), new(190, 1, 1), food, 9, 5000, null));
        var forecast = account.Forecast(10, 2, 50);
        Assert.Equal(allowed, forecast.Covered);
        Assert.Equal(food - 11 * account.HarvestDay, forecast.Provisions.Balance);
        Assert.Equal(account.HarvestDay, forecast.Provisions.Day);
        Assert.Equal(money - 10 - account.RevenueDay / 10, forecast.Funds.Balance);
    }

    [Theory]
    [InlineData(1, 1, 180)]
    [InlineData(5, 21, 40)]
    [InlineData(6, 21, 370)]
    public void ForecastMatchesDailyAccountsAcrossIncomeAndSeasonBoundaries(int month, int day, int horizon)
    {
        var clock = new GameClock(190, month, day);
        var account = new EconomicAccount(300, 6, 13, new(clock, new(189, 1, 1), 7000, 11, 500, null));
        var forecast = account.Forecast(20, 3, horizon);
        long food = 7000, money = 280, minFood = food, minMoney = money;
        for (int i = 1; i <= horizon; i++)
        {
            clock = clock.NextDay();
            food -= 14;
            if (clock.IsXunBoundary) money -= 6;
            minFood = Math.Min(minFood, food);
            minMoney = Math.Min(minMoney, money);
            if (clock.Day != 1) continue;
            if (clock.Month == 7) food += 500;
            if (clock.Month % 3 == 1) money += 13;
        }
        Assert.Equal(minFood, forecast.Provisions.Balance);
        Assert.Equal(minMoney, forecast.Funds.Balance);
    }

    [Theory]
    [InlineData(5000, 25000, -17)]
    [InlineData(5000, 31360, 1)]
    [InlineData(1000, 50000, 0)]
    [InlineData(999, 50000, -1)]
    public void PermanentRecruitsNeedRationsUntilHarvestAndOverAFullYear(long balance, long harvest, long spare)
    {
        var account = new EconomicAccount(4000, 10, 500,
            new(new(190, 6, 21), new(189, 1, 1), balance, 100, harvest, null));
        Assert.Equal(spare, account.RecruitmentRations());
    }

    [Fact]
    public void IndependentAssembliesShareLongTermRationsButConvoysOnlyCostFoodWhileTraveling()
    {
        var account = new EconomicAccount(4000, 10, 500,
            new(new(190, 6, 21), new(189, 1, 1), 5000, 100, 31360, null));
        var recruiting = new CampaignCost(100, 2, 35, Upkeep: 1);
        var shipment = new CampaignCost(100, 3, 20);
        Assert.True(recruiting.Covered(account));
        Assert.False(recruiting.Together(recruiting).Covered(account));
        Assert.True(recruiting.Together(shipment).Covered(account));
    }

    [Fact]
    public void AccountProjectionChargesTheRealIncrementForAColumnOnlyOnce()
    {
        var content = Fixture(3);
        var h = new Harness(content);
        var economy = new OriginalAiProjection(h.Engine, content, 1, new(content, null, h.Engine.Snapshot), true);
        var before = economy.Budget();
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var order = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        var after = economy.Budget();
        var expense = FoodSupplyForecast.DeploymentExpenditure(90000, order.Soldiers, 1);
        Assert.Equal(before.Food.DailyConsumption + expense, after.Food.DailyConsumption);
        Assert.Equal(before.Forecast(100, expense, 20), after.Forecast(0, 0, 20));
        Assert.Equal(FoodSupplyForecast.Capture(h.Engine.Snapshot, 1, 1, h.Engine.Companion), after.Food);
    }

    [Theory]
    [InlineData(199, 100000, 1)]
    [InlineData(198, 100000, 0)]
    [InlineData(199, 1, 0)]
    public void RoutineConvoysKeepPayrollAndPayForTheJourney(uint money, uint food, int expected)
    {
        var basis = SplitTransportFixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id == 1 ? p with { Soldiers = 30000 } : p).ToArray(),
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f.Id == 500 ? f with { DeploymentCost = 100 } : f).ToImmutableArray() }
        };
        var h = new Harness(content, w => w with
        {
            Corps = w.Corps.Select(c => c with { Treasury = new(money, food) }).ToArray()
        });
        Assert.Equal(expected, h.Run(OriginalAiWork.Transport).Submitted);
        Assert.Equal(money - 100L * expected, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
    }

    [Fact]
    public void TwoAttacksHaveToShareOneFoodBalance()
    {
        var basis = SeparateFronts();
        ScenarioInitialState Content(uint food) => basis with
        {
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c with
                { Treasury = new(100000, food) }).ToArray() }
        };
        var funded = new Harness(Content(100000));
        funded.Run(OriginalAiWork.Attack);
        var attacks = funded.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(2, attacks.Select(p => p.SettlementId).Distinct().Count());
        var world = funded.Engine.Snapshot;
        var arrival = new MilitaryArrivalForecast(world, new(basis.Military!));
        int days = world.Units.Max(u => arrival.Estimate(u.Id).Days!.Value) + 10;
        uint shared = (uint)((230 + 20) * days);
        var h = new Harness(Content(shared));
        h.Run(OriginalAiWork.Attack);
        Assert.Equal(3, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).SettlementId);
        var firstOnly = new Harness(Content(shared), w => w with
        {
            Settlements = w.Settlements.Select(p => p.Id == 3 ? p with { Morale = 65 } : p).ToArray()
        });
        firstOnly.Run(OriginalAiWork.Attack);
        Assert.Equal(1, Assert.IsType<DeployUnitCommand>(Assert.Single(firstOnly.Commands)).SettlementId);
    }
}
