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
    [InlineData(20, true, true, true, 7011)]
    [InlineData(27, true, true, true, 7010)]
    [InlineData(20, true, true, true, 7010, true)] // Middle rank, 75% vs 100% with the companion cap.
    public void FinalFormationCanImproveMartialTacticsWithinActualPermissions(
        int power, bool affectsBuildings, bool compatible, bool favorsOther, int expected, bool adjustAllocation = false)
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
        if (adjustAllocation) h.Engine.ConfigureCompanion(new() { AbilitiesAffectTacticAllocation = true });
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(400, command.FormationId);
        Assert.Equal(expected, command.Tactics[1]);
    }

    [Theory]
    [InlineData(3, 14, 10, 509, 509, 7011)] // Tower, flying shot versus repeated shot.
    [InlineData(3, 14, 7, 900, 100, 7010)]  // The officer has a much stronger mounted bow.
    [InlineData(2, 11, 13, 330, 657, 7010)] // Mobile, reverse the preferred family.
    [InlineData(0, 11, 10, 100, 700, 7011)] // No preference between the two families.
    [InlineData(23, 11, 10, 100, 700, 7011)] // Both families favored.
    public void MartialChoiceCombinesFormationAllocationAndPersonalProficiency(
        int preference, int mounted, int crossbow, int mountedSkill, int crossbowSkill, int expected)
    {
        var basis = Fixture(2);
        var content = basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with
            {
                LearnedTactics = [7010, 7011],
                TacticProficiencies = o.State.TacticProficiencies.SetItem(2, mountedSkill).SetItem(3, crossbowSkill)
            } } : o).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 2, TacticEffect.Martial, mounted, 9, 0, true, true, [400]),
                    new(7011, 3, TacticEffect.Martial, crossbow, 9, 0, true, true, [400])],
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with
                    { Tactics = new(15, 2, preference == 23 ? [2, 3] : [preference], []) })
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Tactics[1]);
    }

    [Theory]
    [InlineData(6, 700, 7011)]
    [InlineData(13, 600, 7010)]
    public void AWaterCrossingOnlyUsesTheShipBonusAtWaterContact(int waterEnd, int land, int expected)
    {
        var basis = AssaultFixture(waterEnd);
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7010, 7011] } }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 2, TacticEffect.Martial, 11, 9, 0, true, true, [600, 700, 801]),
                    new(7011, 3, TacticEffect.Martial, 13, 9, 0, true, true, [600, 700, 801])],
                Formations = basis.Military.Formations.Select(f => f.Id is 600 or 700 or 801
                    ? f with { Tactics = new(15, 2, f.Id == 801 ? [2] : [3], []) } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(land, command.FormationId);
        Assert.Equal(801, command.NavalFormationId);
        Assert.All(command.Tactics.Values, id => Assert.Equal(expected, id));
    }

    [Theory]
    [InlineData(true, 7011)]
    [InlineData(false, 7010)]
    public void OnlyUsableFinalSelectionsContributeToLinks(bool partnersCanFire, int expected)
    {
        var basis = Fixture(5);
        var content = basis with
        {
            Officers = basis.Officers.Select(o => o with { State = o.State with
                { LearnedTactics = o.State.Id == 1 ? [7010, 7011] : partnersCanFire ? [7012, 7013] : [7013] } }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 2, TacticEffect.Martial, 14, 9, 0, true, true, [400]),
                    new(7011, 3, TacticEffect.Martial, 13, 9, 0, true, true, [400]),
                    new(7012, 2, TacticEffect.Martial, 18, 9, 0, true, false, [400]),
                    new(7013, 3, TacticEffect.Martial, 10, 9, 0, true, partnersCanFire, [400])],
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with { Tactics = new(15, 2, [], []) })
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.OfficerIds.Length);
        Assert.Equal(expected, command.Tactics[1]);
        Assert.Equal(7013, command.Tactics[2]);
    }

    [Theory]
    [InlineData(false, 7010)]
    [InlineData(true, 7011)]
    public void FieldUnitsCanExploitTheTargetsMartialVulnerability(bool vulnerable, int expected)
    {
        var basis = Fixture(4);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { LearnedTactics = [7010, 7011] } } : o).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 0, TacticEffect.Martial, 19, 9, 0, true, false, [400]),
                    new(7011, 1, TacticEffect.Martial, 14, 9, 0, true, false, [400])],
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with
                    { MartialTacticVulnerabilities = vulnerable ? [1] : [] })
            }
        }, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(OriginalAiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Tactics[1]);
    }
}
