using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    // The port and pass belong to the same city. The straight approach misses the city by one cell.
    private static ScenarioInitialState PortApproach(uint garrison, int range = 12, int speed = 10, int power = 1)
    {
        var basis = Fixture();
        var map = basis.Military!;
        return basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 0, Morale = 0 },
                basis.Settlements[1] with { X = 7, Y = 2, Soldiers = garrison },
                basis.Settlements[1] with { Id = 3, Kind = SettlementKind.Facility, Soldiers = 10324 },
                basis.Settlements[0] with { Id = 4, Kind = SettlementKind.Facility, X = 3, Soldiers = 60000 }],
            Officers = basis.Officers.Select(o => o.State.OwnerId == 1 ? o with
                { State = o.State with { SettlementId = 4 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [3] = 2, [4] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "pass", [4] = "port" },
            Military = map with
            {
                Places = [map.Places[0], map.Places[1] with { Position = new(37, 12), Attack = new(range, false),
                    Combat = new(power, 1, 1, 1, 10) }, map.Places[1] with { Id = 3 },
                    map.Places[0] with { Id = 4, Position = new(17, 7) }],
                Formations = map.Formations.Select(f => f with { MovementBudget = speed }).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 5 ? 4 :
                    i % 20 < 10 ? 2 : 3)).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(6948, 12, 10, 2)]     // Easier city on the approach to the designated pass
    [InlineData(6948, 1, 10, 3)]      // Crossing a region alone is harmless
    [InlineData(6948, 12, 100, 3)]    // Cross before the first combat phase
    [InlineData(12000, 12, 10, 3)]    // A stronger city need not replace a viable raid
    [InlineData(100000, 12, 10, 0)]   // Isolated column facing an overwhelming garrison
    [InlineData(100000, 1, 10, 3)]
    public void AttackComparesTheCityCoveringThePass(int garrison, int range, int speed, int expected)
    {
        var h = new Harness(PortApproach((uint)garrison, range, speed));
        var result = h.Military.Run(OriginalAiWork.Attack, 1, h.State, new(1, OriginalAiMode.TargetSettlement, null, 3));
        Assert.Equal(0, result.Rejected);
        if (expected == 0) { Assert.Empty(h.Commands); return; }
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(4, command.SettlementId);
        Assert.Equal(expected, command.Order.SettlementId);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2000, 2)]
    public void ActualFireCanMakeAnOtherwiseViablePassAttackTooCostly(int power, int expected)
    {
        var h = new Harness(PortApproach(12000, power: power));
        h.Military.Run(OriginalAiWork.Attack, 1, h.State, new(1, OriginalAiMode.TargetSettlement, null, 3));
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AutonomousAttackRechecksWhetherTheCoveringCityCanFire(bool confused, int count)
    {
        var h = new Harness(PortApproach(100000), w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 && confused ? s with { ConfusionDaysRemaining = 8 } : s).ToArray()
        });
        Assert.Equal(count, h.Run(OriginalAiWork.Attack, 1).Submitted);
        if (count > 0) Assert.Equal(3, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Fact]
    public void ACityAlreadyPinnedByAnotherColumnDoesNotDivertTheAttack()
    {
        var h = new Harness(PortApproach(6948), w => w with
        {
            Units = [new(900, 1, new(37, 11), 10000)
            {
                ServicePlaceId = 4, FormationId = 400, Morale = 100,
                ContactTarget = new(2, true), Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        h.Military.Run(OriginalAiWork.Attack, 1, h.State, new(1, OriginalAiMode.TargetSettlement, null, 3));
        Assert.Equal(3, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Fact]
    public void RangeIndexCountsABuildingOnlyOnceWhenTheColumnSpansBlocks()
    {
        var content = PortApproach(6948);
        var h = new Harness(content);
        var map = new MilitaryThreatMap(new(content.Military!), h.Engine.Snapshot.Settlements);
        List<MilitaryThreatMap.Site> sites = [];
        var body = new MapOccupancy(new(40, 7), new(5, 5));
        map.Collect(body, 3, sites);
        Assert.Equal(2, Assert.Single(sites).Id);
        map.Collect(body, 2, sites);
        Assert.Empty(sites);
    }

    [Theory]
    [InlineData(0, 9, 18000)]
    [InlineData(1, 9, 18000)]
    [InlineData(2, 9, 0)]
    [InlineData(0, 12, 0)]
    public void OnlyAnEscortInTheSamePlaceAtTheSameTimeCanHelp(int wait, int unit, int expected)
    {
        var main = new MarchRisk();
        main.Interceptors[9] = (25000, 3, 5);
        var escort = new MarchRisk();
        escort.Interceptors[unit] = (25000, 3, 5);
        var exposure = new WaveExposure();
        exposure.Add(main, 0, 9000);
        exposure.Add(escort, wait, 9000);
        Assert.Equal(expected, exposure.EffectiveCredit(18000, new(105, 60, 170)));
    }

    [Theory]
    [InlineData(3, 6000)]
    [InlineData(4, 0)]
    public void TwoEscortsMustOverlapToCombineTheirStrength(int secondArrival, int expected)
    {
        var main = new MarchRisk();
        main.Interceptors[9] = (25000, 1, 7);
        var escort = new MarchRisk();
        escort.Interceptors[9] = (25000, 0, 3);
        var exposure = new WaveExposure();
        exposure.Add(main, 0, 6000);
        exposure.Add(escort, 1, 6000, escort: true);
        exposure.Add(escort, secondArrival, 6000, escort: true);
        Assert.Equal(expected, exposure.EffectiveCredit(6000, new(105, 60, 170)));
    }

    [Fact]
    public void SimultaneousColumnsShareFireButSeparateDaysAndBuildingsStillCount()
    {
        Assert.Equal(1050, WaveExposure.SharedFireLoss([
            new(1, 1, 4, 100), new(1, 2, 3, 200), new(1, 3, 5, 150),
            new(1, 8, 9, 50), new(2, 1, 5, 100)]));
    }
}
