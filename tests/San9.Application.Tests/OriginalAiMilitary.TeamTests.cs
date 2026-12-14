using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{

    [Fact]
    public void ASecondTeamCanTakeAStrategistAfterItsCommanderWasReserved()
    {
        var basis = WaveFixture(8, 20000);
        var content = basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id is 3 or 4
                ? o with { State = o.State with { LearnedTactics = [7010] } } : o).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 7, TacticEffect.Confusion, 10, 1, 0, true, true, [400])]
            }
        };
        var h = new Harness(content);
        Assert.Equal(2, h.Run(OriginalAiWork.Attack, 2).Submitted);
        var commands = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(new[] { 1, 2 }, commands.Select(c => c.OfficerIds[0]));
        Assert.All(commands, c => Assert.Single(c.Tactics.Values, t => t == 7010));
        Assert.Contains(h.Engine.Snapshot.Officers, o => o.SettlementId == 1 && o.IsServing);
    }

    [Theory]
    [InlineData(14, true, true, true, 7011)]
    [InlineData(14, true, true, false, 7010)]
    [InlineData(14, false, true, false, 7011)]
    [InlineData(14, true, false, false, 7011)]
    [InlineData(20, true, true, true, 7010)]
    public void FinalFormationCanImproveMartialTacticsWithinActualPermissions(
        int power, bool affectsBuildings, bool compatible, bool favorsOther, int expected)
    {
        var basis = Fixture(2);
        var content = basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { LearnedTactics = [7010, 7011] } } : o).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 2, TacticEffect.Martial, power, 1, 0, true, affectsBuildings, compatible ? [400] : [600]),
                    new(7011, 3, TacticEffect.Martial, 13, 1, 0, true, true, [400]),
                    new(7012, 3, TacticEffect.Martial, 40, 1, 0, true, true, [400])],
                Formations = basis.Military.Formations.Select(f => f.Id == 400
                    ? f with { Tactics = new(15, 2, favorsOther ? [3] : [], []) } : f).ToImmutableArray()
                    .Add(basis.Military.Formations[0] with { Id = 600, IsCommon = false })
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(400, command.FormationId);
        Assert.Equal(expected, command.Tactics[1]);
    }
}
