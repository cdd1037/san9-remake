using San9.Core.Domain;

namespace San9.Core.Tests;

public sealed class NavigationLookaheadTests
{
    private static BattlefieldMap Map() => new(100, 30, new int[3000], [new(0, 10, null)]);

    [Fact]
    public void StageShortensSearchWithoutBecomingCommandArrival()
    {
        var map = Map();
        var target = new MapOccupancy(new(452, 52), new(1, 1));
        var first = map.Navigate(new(12, 52), target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 70);
        Assert.NotNull(first.Lookahead);
        long full;
        using (var diagnostics = new PathSearchDiagnostics())
        {
            map.Navigate(first.Position, target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 70);
            full = diagnostics.Expanded;
        }
        using (var diagnostics = new PathSearchDiagnostics())
        {
            var next = map.Navigate(first.Position, target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 70, lookahead: first.Lookahead);
            Assert.Equal(first.Lookahead, next.Lookahead);
            Assert.False(next.Arrived);
            Assert.True(diagnostics.Expanded < full);
        }
        var step = first;
        for (int day = 0; day < 100 && !step.Arrived; day++)
            step = map.Navigate(step.Position, target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 70, lookahead: step.Lookahead);
        Assert.True(step.Arrived);
        Assert.Equal(target.Position, step.Position);
        Assert.Null(step.Lookahead);
    }

    [Fact]
    public void RealArrivalStopsMovementBeforeStage()
    {
        var target = new MapOccupancy(new(202, 52), new(1, 1));
        var step = Map().Navigate(new(12, 52), target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 3000,
            lookahead: new(new(452, 52)));
        int spent = step.Spent;
        for (int day = 0; day < 100 && !step.Arrived; day++)
        {
            step = Map().Navigate(step.Position, target, NavigationArrival.Point, new(1, 1), TravelMode.Land, [], 3000, lookahead: step.Lookahead);
            spent += step.Spent;
        }
        Assert.True(step.Arrived);
        Assert.Equal(target.Position, step.Position);
        Assert.Equal(1900, spent);
        Assert.Null(step.Lookahead);
    }

    [Theory]
    [InlineData(134, false)] // 25 cells including the start
    [InlineData(135, true)]
    public void OnlyLongFixedRoutesSaveAnIntermediatePoint(int x, bool staged)
    {
        var step = Map().Navigate(new(12, 52), new(new(x, 52), new(1, 1)), NavigationArrival.Point,
            new(1, 1), TravelMode.Land, [], 70);
        Assert.Equal(staged ? new WorldPosition(132, 52) : (WorldPosition?)null, step.Lookahead?.Position);
    }

    [Fact]
    public void FinalCellCenterCannotDelayAnOffCenterDestination()
    {
        var target = new MapOccupancy(new(134, 52), new(1, 1));
        var step = Map().Navigate(new(132, 52), target, NavigationArrival.Point, new(1, 1),
            TravelMode.Land, [], 20, lookahead: new(new(132, 52)));
        Assert.True(step.Arrived);
        Assert.Equal(target.Position, step.Position);
    }

    [Fact]
    public void NearStageIsReleasedBeforeSpendingMovementOnIt()
    {
        var step = Map().Navigate(new(112, 52), new(new(112, 102), new(1, 1)), NavigationArrival.Point,
            new(1, 1), TravelMode.Land, [], 40, lookahead: new(new(132, 52)));
        Assert.Equal(new(112, 56), step.Position);
        Assert.Null(step.Lookahead);
    }

    [Fact]
    public void MovingTargetKeepsRecoveryHistoryWithoutAnIntermediatePoint()
    {
        var step = Map().Navigate(new(12, 52), new(new(452, 52), new(1, 1)), NavigationArrival.Point,
            new(1, 1), TravelMode.Land, [], 40, lookahead: new(new(12, 102), new(8, 52), 2), movingTarget: true);
        Assert.Equal(new(16, 52), step.Position);
        Assert.Equal(new NavigationLookahead(null, new(12, 52), 1), step.Lookahead);
    }
}
