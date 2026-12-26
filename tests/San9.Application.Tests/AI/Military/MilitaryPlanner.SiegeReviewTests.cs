using San9.Application.Diagnostics;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.Tests.AI.Military.MilitaryScenario;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static UnitState SiegeColumn(int id, int commander, int x, uint soldiers) =>
        Column(id, commander, x, soldiers, new(MilitaryOrderKind.AttackSettlement, null, 2));

    private static UnitState Defender(int id, int x) =>
        Column(id, 100, x, 10000, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 }, home: 2) with
        { OwnerId = 2, CorpsId = 2, ContactTarget = new(900, false) };

    private static ScenarioInitialState SiegeFixture(uint defenders, int? firepower = null, bool breach = false)
    {
        var content = WaveFixture(6, defenders);
        var military = content.Military!;
        var infantry = military.Formations[0] with { Attack = new(5, breach), Combat = new(10, 1, breach ? 300 : 1, 10, 50) };
        return content with { Military = military with
        {
            Formations = [infantry, military.Formations[1], infantry with { Id = 600, MovementBudget = 1 }],
            Places = [military.Places[0], firepower is int power ? military.Places[1] with
                { Attack = new(12, false), Combat = new(power, 1, 1, 1, 50) } : military.Places[1]]
        } };
    }

    [Theory]
    [InlineData(900, 901, false)]
    [InlineData(900, 901, true)]
    [InlineData(901, 900, false)]
    [InlineData(901, 900, true)]
    public void WithdrawingTheVanguardAlsoReleasesTheLateColumnRegardlessOfRosterOrder(int first, int second, bool reverse)
    {
        var front = SiegeColumn(first, 2, 57, 5000);
        var rear = SiegeColumn(second, 3, 42, 5000) with { FormationId = 600 };
        var content = SiegeFixture(20000);
        var h = new Harness(content, w => reverse ? WithUnits(w, rear, front) : WithUnits(w, front, rear));
        Assert.Equal(2, h.Run(AiWork.Retreat).Submitted);
        Assert.Equal([front.Id, rear.Id], h.Commands.Cast<OrderUnitCommand>().Select(c => c.UnitId));
        Assert.All(h.Engine.Snapshot.Units, u => Assert.Equal(MilitaryOrderKind.Return, u.Order!.Kind));
        Assert.Equal(0, h.Run(AiWork.Attack).Submitted);
        Assert.Empty(h.Military.Campaigns);

        // A fresh corps turn can reconsider the same objective.
        var next = new Harness(content, _ => h.Engine.Snapshot);
        Assert.True(next.Run(AiWork.Attack).Submitted > 0);
    }

    [Fact]
    public void LosingSupportReopensTheDecisionOfAColumnThatWasGoingToStay()
    {
        var front = SiegeColumn(900, 2, 57, 4000);
        var support = SiegeColumn(901, 3, 47, 4000) with { Morale = 10 };
        var h = new Harness(SiegeFixture(20000), w => WithUnits(w, front, support));
        Assert.Equal(2, h.Run(AiWork.Retreat).Submitted);
        Assert.Equal([901, 900], h.Commands.Cast<OrderUnitCommand>().Select(c => c.UnitId));
    }

    [Fact]
    public void AColumnThatCannotSurviveToItsFirstAttackLeavesThePromiseOpen()
    {
        var trace = new AttackDiagnostics(1);
        var column = SiegeColumn(900, 2, 27, 1);
        var h = new Harness(WithRequester(Fixture()), w => WithUnits(WithPromise(w), column, Defender(901, 28)),
            diagnostics: trace);
        Assert.Equal(1, h.Run(AiWork.FulfillRequest).Submitted);
        var review = Assert.Single(trace.Requests);
        var lead = Assert.Single(review.Columns);
        Assert.Equal(StrikeAssessment.LostBeforeContact, lead.Assessment);
        Assert.True(lead.FireDay > lead.LastDay);
        Assert.Equal(RequestAssessment.Dispatched, review.Assessment);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(6000, 2)]
    public void ARequestCanKeepOneVanguardOnlyIfItCanSurviveToTheNextOrders(int? firepower, int withdrawals)
    {
        // Even together the two columns fall below the ordinary withdrawal floor.
        var content = WithRequester(SiegeFixture(30000, firepower));
        var lead = SiegeColumn(900, 2, 62, 5000);
        var late = SiegeColumn(901, 3, 27, 5000) with { FormationId = 600 };
        var h = new Harness(content, w => WithUnits(WithPromise(w, 1), late, lead));
        Assert.Equal(withdrawals, h.Run(AiWork.Retreat).Submitted);
        Assert.Contains(h.Commands, c => c is OrderUnitCommand { UnitId: 901 });
        Assert.Equal(0, h.Run(AiWork.FulfillRequest).Attempts);
        Assert.Equal(withdrawals == 2, h.Military.AbandonedTargets.Contains(2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectedOrUnaffordableWithdrawalsLeaveActualSupportInPlace(bool reject)
    {
        var front = SiegeColumn(901, 2, 57, 5000);
        var rear = SiegeColumn(900, 3, 42, 5000) with { FormationId = 600 };
        var h = new Harness(SiegeFixture(20000), w => WithUnits(w, rear, front), reject: reject);
        var report = h.Run(AiWork.Retreat, reject ? 20 : 1);
        Assert.Equal(901, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
        Assert.Equal(reject ? 0 : 1, report.Submitted);
        Assert.Equal(MilitaryOrderKind.AttackSettlement, h.Engine.Snapshot.Units.Single(u => u.Id == 900).Order!.Kind);
        Assert.Empty(h.Military.AbandonedTargets);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(6000, 0)]
    public void AReliefColumnNeedsTheVanguardToSurviveUntilItArrives(int? firepower, int expected)
    {
        var basis = SiegeFixture(22000, firepower);
        var front = SiegeColumn(900, 2, 62, 5000);
        var h = new Harness(basis, w => WithUnits(w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 30000 } : s).ToArray()
        }, front));
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
    }

    [Fact]
    public void ATrappedVanguardCannotSupportALaterAttackAfterItsProjectedDefeat()
    {
        var front = SiegeColumn(900, 2, 62, 5000);
        var rear = SiegeColumn(901, 3, 37, 5000);
        var h = new Harness(SiegeFixture(20000, 6000), w => WithUnits(w, front, rear),
            rejectCommand: c => c is OrderUnitCommand { UnitId: 900 });
        var report = h.Run(AiWork.Retreat);
        Assert.Equal(1, report.Rejected);
        Assert.Equal(1, report.Submitted);
        Assert.Equal([900, 901], h.Commands.Cast<OrderUnitCommand>().Select(c => c.UnitId));
        Assert.Empty(h.Military.AbandonedTargets);
    }

    [Theory]
    [InlineData(false, false, 2000u, 0)]
    [InlineData(false, false, 8000u, 0)]
    [InlineData(true, false, 8000u, 1)]
    [InlineData(true, true, 8000u, 1)]
    [InlineData(true, false, 13000u, 0)]
    [InlineData(true, true, 13000u, 0)]
    public void ADefensiveSortieCountsOnceEvenOnItsFirstDay(bool intercept, bool fresh, uint soldiers, int retreats)
    {
        var front = SiegeColumn(900, 2, 62, soldiers);
        var enemy = Defender(901, 63);
        if (fresh) enemy = enemy with { HasEnteredDailyCycle = false, ContactTarget = null };
        if (!intercept) enemy = enemy with
        {
            Order = new(MilitaryOrderKind.Move, new(47, 7), null), ContactTarget = null
        };
        var h = new Harness(SiegeFixture(10000), w => WithUnits(w, front, enemy));
        Assert.Equal(retreats, h.Run(AiWork.Retreat).Submitted);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void ADisabledColumnAtTheWallsStillRevealsTheDefendingSortie(bool atSiege, int retreats)
    {
        int x = atSiege ? 62 : 17;
        var front = SiegeColumn(900, 2, x, 15000) with
        {
            Condition = UnitCondition.NoFormation, ConditionDaysRemaining = 3,
            ContactTarget = atSiege ? new(2, true) : null
        };
        var rear = SiegeColumn(901, 3, 47, 8000);
        var enemy = Defender(902, x + 1);
        var h = new Harness(SiegeFixture(10000), w => WithUnits(w, front, rear, enemy));
        Assert.Equal(retreats, h.Run(AiWork.Retreat).Submitted);
        if (atSiege) Assert.Equal(901, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
    }

    [Theory]
    [InlineData(false, false, 30, 0)]
    [InlineData(true, false, 30, 1)]
    [InlineData(true, true, 30, 0)]
    [InlineData(true, true, 6000, 1)]
    public void DamagedColumnsUnderFirePressOnWhenTheyCanBreachThisXun(bool wounded, bool breach, int firepower, int retreats)
    {
        var content = SiegeFixture(20000, firepower, breach);
        var front = SiegeColumn(900, 2, 62, 9000) with { Wounded = wounded ? 1000u : 0 };
        var h = new Harness(content, w => WithUnits(w, front));
        Assert.Equal(retreats, h.Run(AiWork.Retreat).Submitted);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(6000, 1)]
    public void ReinforcementsMustArriveBeforeTheVanguardFalls(int firepower, int retreats)
    {
        var front = SiegeColumn(900, 2, 62, 5000);
        var support = SiegeColumn(901, 3, 37, 15000);
        var h = new Harness(SiegeFixture(20000, firepower), w => WithUnits(w, front, support));
        Assert.Equal(retreats, h.Run(AiWork.Retreat).Submitted);
        if (retreats > 0) Assert.Equal(900, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
    }
}
