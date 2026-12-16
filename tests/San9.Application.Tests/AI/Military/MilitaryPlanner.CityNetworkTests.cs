using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    [Fact]
    public void OrdinaryMilitaryUsesImportedLinksWithoutGeographicCityConnections()
    {
        var content = Fixture() with { CityConnections = [] };
        var harness = new Harness(content);
        var report = harness.Run(AiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(2, Assert.IsType<DeployUnitCommand>(Assert.Single(harness.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SessionLoadsAndRestoresOnlyTheImportedMilitaryLinks(bool empty)
    {
        var content = Fixture() with { MilitaryCityConnections = empty ? [] : [new(2, 1)] };
        var session = GameSession.Start(content, 190);
        var network = session.View.Rules.MilitaryCities;
        Assert.Equal(content.MilitaryCityConnections.ToArray(), network.Connections.ToArray());
        Assert.False(network.AreNeighbors(1, 2));
        Assert.NotEmpty(session.View.CityConnections);
        var changed = session.View.ForWorld(session.View.World with
        {
            Settlements = session.View.World.Settlements.Select(s => s with { OwnerId = 1, Soldiers = 1 }).ToArray()
        });
        Assert.Same(network, changed.Rules.MilitaryCities);
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        Assert.NotSame(network, restored.View.Rules.MilitaryCities);
        Assert.Equal(network.Connections.ToArray(), restored.View.Rules.MilitaryCities.Connections.ToArray());
    }
}
