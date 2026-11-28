using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class NaturalDeathReturnTimingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuarterlyDeathCancelsRecruitmentBeforeTodaysCommands(bool useQuarterlyEntry)
    {
        var places = new PersonnelRulebook([new(10, new(0, 0)), new(20, new(1000, 0))]);
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 0) { LeaderId = 1 }, new(2, 0) { LeaderId = 2 }],
            [new(10, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100), new(20, 2, 0, 100, 100, 0, 0, 0, 100, 0, 100)],
            [new(1, 1, 10, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler },
             new(2, 2, 20, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler },
             new(3, 1, 10, new(70, 70, 70, 70), false),
             new(4, null, 20, new(70, 70, 70, 70), false) { Status = OfficerStatus.Free, BirthYear = 90 }], corps: [new San9.Core.Domain.CorpsState(1, 1, 1, new(1000, 1000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, 2, new(1000, 1000)) { IsRoot = true }]);
        var mutation = world.BeginMutation();
        mutation.SetClock(new(191, 1, 1));
        var mission = new PersistentTask(Guid.NewGuid(), PersonnelMissions.RecruitKind, "system", 1, 3, 10,
            new(190, 12, 26), new(191, 1, 25), 5, 0)
        { Journey = new(20, 4, null) { Route = new(new(0, 0), new(1000, 0), false) } };
        mutation.SetSimulation(mutation.Simulation with { Tasks = [mission] });
        if (useQuarterlyEntry) NaturalMortality.Apply(mutation, new() { Personnel = places }, []);
        else OfficerDeath.Resolve(mutation, 4, OfficerDeathCause.Natural, new() { Personnel = places }, [], afterDailyCommands: false);
        var returned = Assert.Single(mutation.Simulation.Tasks);
        Assert.Equal(PersonnelReturns.Kind, returned.Kind);
        // The saved outbound countdown has 25 days left. The current return route takes 34.
        Assert.Equal(9, returned.Journey!.ReturnLeg!.CountdownDays);
        Assert.Equal(new GameClock(191, 1, 9), returned.Due);
        Assert.False(returned.Journey!.ReturnLeg!.AfterDailyCommands);
    }
}
