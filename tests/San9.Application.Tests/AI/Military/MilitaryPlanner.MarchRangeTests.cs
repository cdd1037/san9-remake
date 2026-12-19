using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Fact]
    public void AttackFindsTheObjectiveWithoutCityLinks()
    {
        var content = Fixture() with { CityConnections = [] };
        var harness = new Harness(content);
        var report = harness.Run(AiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(2, harness.SingleDeployment().Order.SettlementId);
    }

    [Fact]
    public void ReliefAndTransportUseTheActualRearPost()
    {
        var basis = SplitTransportFixture();
        var content = basis with
        {
            // The relieving post controls the only approach to the home city.
            Military = basis.Military! with { BlockedCells = [new(3, 0), new(3, 2)] },
            Settlements = basis.Settlements.Select(s => s.Id == 1
                ? s with { Soldiers = 12000, Durability = 600, MaxDurability = 600 } : s).ToArray()
        };
        var relief = new Harness(content, w => EnemyArmy(w));
        Assert.Equal(1, relief.Run(AiWork.Deploy, 1).Submitted);
        var column = relief.SingleDeployment();
        Assert.Equal(3, column.SettlementId);
        Assert.Equal(MilitaryOrderKind.AttackUnit, column.Order.Kind);
        Assert.Equal(900, column.Order.UnitId);

        var supply = new Harness(content);
        Assert.Equal(1, supply.Run(AiWork.Transport, 1).Submitted);
        var convoy = Assert.IsType<TransportUnitCommand>(Assert.Single(supply.Commands));
        Assert.Equal(3, convoy.SettlementId);
        Assert.Equal(1, convoy.DestinationId);
    }

    [Fact]
    public void MarchRangeReusesTerrainAcrossOwnershipChangesButTracksRebuiltSites()
    {
        var definition = new ScenarioSessionDefinition(WithConstruction(Fixture()));
        var ranges = definition.Rules.MarchRanges!;
        var places = definition.CreateWorld(190).CreateSnapshot().Settlements;
        var post = places.First() with { Id = 3, Kind = SettlementKind.Facility, Facility = new(700, new(27, 7)) };
        var near = ranges.For([.. places, post]);
        Assert.Equal(2, near.From(1)[3]);
        Assert.Same(near.From(1), ranges.For([.. places, post with { OwnerId = 2 }]).From(1));
        var moved = ranges.For([.. places, post with { Facility = new(700, new(47, 7)) }]);
        Assert.Equal(4, moved.From(1)[3]);
        Assert.Equal(2, near.From(1)[3]);
        Assert.DoesNotContain(3, ranges.For(places).From(1).Keys);
    }

    [Theory]
    [InlineData(false, 6)]
    [InlineData(true, 18)]
    public void NearestCityAcrossWaterUsesActualSailingSpeed(bool slow, int days)
    {
        var basis = Fixture();
        var map = basis.Military!;
        var content = basis with { Military = map with
        {
            BasicNavalFormationId = 800,
            Terrains = [.. map.Terrains, new(1, null, 1) { IsWater = true }],
            TerrainIds = map.TerrainIds.Select((id, i) => i % 20 is >= 2 and <= 7 ? 1 : id).ToImmutableArray(),
            Formations = [.. map.Formations, map.Formations[0] with
                { Id = 800, MovementBudget = slow ? 2 : 10, TravelMode = TravelMode.Water }]
        } };
        var definition = new ScenarioSessionDefinition(content);
        var places = definition.CreateWorld(190).CreateSnapshot().Settlements;
        Assert.Equal(days, definition.Rules.MarchRanges!.For(places).From(1)[2]);
    }
}
