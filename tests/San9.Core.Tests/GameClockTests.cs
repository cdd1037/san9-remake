using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class GameClockTests
{
    [Fact]
    public void EraBoundaryHasNoGapOrYearZero()
    {
        var last = new GameClock(-1, 12, 30);
        var first = new GameClock(1, 1, 1);
        Assert.Equal(-1, last.DayNumber);
        Assert.Equal(0, first.DayNumber);
        Assert.Equal(first, last.NextDay());
        Assert.Equal(44, last.CycleDay(45));
        Assert.Equal(0, last.CycleDay(45, 1));
        Assert.Equal(new PeriodBoundary(true, true, true, true), first.Boundary);
        Assert.Equal(new GameClock(-1, 1, 1), new GameClock(-2, 12, 21).Advance());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameClock(0, 1, 1));
    }

    [Theory]
    [InlineData(-221, 15, -206)]
    [InlineData(-15, 15, 1)]
    [InlineData(1, -15, -15)]
    [InlineData(190, 15, 205)]
    public void YearOffsetsAndInclusiveAgesUseTheSameCalendar(int start, int offset, int end)
    {
        Assert.Equal(end, GameYear.Add(start, offset));
        Assert.Equal(offset + 1, GameYear.InclusiveYears(start, end));
    }

    [Fact]
    public void Advance_MovesAcrossXunMonthAndYearBoundaries()
    {
        GameClock clock = new(190, 12, XunIndex.Middle);

        clock = clock.Advance();
        Assert.Equal(new GameClock(190, 12, XunIndex.Late), clock);

        clock = clock.Advance();
        Assert.Equal(new GameClock(191, 1, XunIndex.Early), clock);
    }
}
