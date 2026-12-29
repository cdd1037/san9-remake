using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Strategy;

public sealed partial class StrategyActionsTests
{
    [Fact]
    public void RootCorpsSkipsDistantAlienatePreferenceButManualOrdersCanReachIt()
    {
        var basis = Fixture();
        var content = basis with { Officers = [.. basis.Officers, Person(30, 3, 3, 60)] };
        var h = new Harness(content, w => w with { Relations = [new(1, 2, 0), new(1, 3, 0), new(2, 3, 20)] });
        h.State = h.State with { Corps = [new(1, 3)] };
        Assert.Equal(1, h.Run(AiWork.Alienate).Submitted);
        var automatic = Assert.IsType<AlienateCommand>(Assert.Single(h.Commands));
        Assert.Contains(automatic.TargetOfficerId, new[] { 4, 9 });
        Assert.True(h.Engine.Execute(new("player"), new AlienateCommand(Guid.NewGuid(), 1,
            h.Engine.Snapshot.Simulation.NextSequence, automatic.OfficerId == 11 ? 12 : 11, 30)).Submission.Accepted);
    }

    [Fact]
    public void AutomaticAlienateSkipsManualDispatchBeforeShufflingButManualFollowUpIsAllowed()
    {
        var h = new Harness(draw: _ => throw new InvalidOperationException("Only one target remains."));
        Assert.True(h.Engine.Execute(new("player"), new AlienateOfficersCommand(Guid.NewGuid(), 1, 0, [11], 4))
            .Submission.Accepted);
        Assert.Equal(1, h.Run(AiWork.Alienate, 3).Submitted);
        Assert.Equal(9, Assert.IsType<AlienateCommand>(Assert.Single(h.Commands)).TargetOfficerId);
        Assert.Equal(AiWorkEnd.NoCandidates, h.Run(AiWork.Alienate).End);

        var snapshot = h.Engine.Snapshot;
        int actor = snapshot.Officers.Single(p => p.OwnerId == 1 && p.SettlementId == 1 && !p.Acted).Id;
        Assert.True(h.Engine.Execute(new("player"), new AlienateCommand(Guid.NewGuid(), 1,
            snapshot.Simulation.NextSequence, actor, 4)).Submission.Accepted);
    }

    [Theory]
    [InlineData(59, 59, 59, 59, 0)]
    [InlineData(60, 59, 59, 59, 1)]
    [InlineData(59, 60, 59, 59, 1)]
    [InlineData(59, 59, 60, 59, 1)]
    [InlineData(59, 59, 59, 60, 1)]
    [InlineData(59, 91, 59, 59, 0)]
    public void AlienateRequiresAtLeastOneEffectiveAbilityOfSixty(int war, int intelligence, int politics, int leadership, int submissions)
    {
        var h = new Harness(change: world => world with
        {
            Officers = world.Officers.Select(p => p.Id == 4
                ? p with { BaseAbilities = new(war, intelligence, politics, leadership) }
                : p.OwnerId == 2 ? p with { BaseAbilities = p.BaseAbilities with { Intelligence = 100 } } : p).ToArray()
        }, draw: _ => throw new InvalidOperationException("Filtered and single-target lists need no ordering draws."));
        Assert.Equal(submissions, h.Run(AiWork.Alienate).Submitted);
        if (submissions > 0) Assert.Equal(4, Assert.IsType<AlienateCommand>(Assert.Single(h.Commands)).TargetOfficerId);
        else Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(59, 0, 0, 0)]
    [InlineData(60, 0, 0, 1)]
    [InlineData(60, 1, 0, 0)]
    [InlineData(59, 0, 1, 1)]
    [InlineData(66, 1, 1, 1)]
    public void AlienateMinimumAbilityUsesInjuryAndTreasureBonuses(int war, int injury, int bonus, int submissions)
    {
        var basis = Fixture();
        var content = basis with { Information = basis.Information with
        {
            Treasures = [new(700, "item", 1, 0, null) { AbilityBonuses = new(bonus, 0, 0, 0) }],
            TreasureStates = [new(700, new OfficerTreasurePlacement(4))]
        } };
        var h = new Harness(content, change: world => world with
        {
            Officers = world.Officers.Select(p => p.Id == 4
                ? p with { BaseAbilities = new(war, 30, 30, 30), Injury = injury }
                : p.OwnerId == 2 ? p with { BaseAbilities = p.BaseAbilities with { Intelligence = 100 } } : p).ToArray()
        }, draw: _ => throw new InvalidOperationException("A single target needs no ordering draw."));
        Assert.Equal(submissions, h.Run(AiWork.Alienate).Submitted);
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 9)]
    public void AlienatePlanningOrderCanPreferEitherEligibleTarget(bool preferLater, int expectedTarget)
    {
        var h = new Harness(draw: maximum =>
        {
            Assert.Equal(2, maximum); // Only the two eligible subjects participate, never the ruler.
            return preferLater ? 0 : maximum - 1;
        });

        Assert.Equal(1, h.Run(AiWork.Alienate).Submitted);

        var command = Assert.IsType<AlienateCommand>(Assert.Single(h.Commands));
        Assert.Equal(expectedTarget, command.TargetOfficerId);
        Assert.Contains(h.Engine.Snapshot.Simulation.Tasks, task => task.OfficerId == command.OfficerId &&
            task.Kind == "strategy-alienate");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AlienateZeroOrOneCandidateDoesNotDrawForOrder(bool hasTarget, int expectedSubmissions)
    {
        var h = new Harness(change: world => world with
        {
            Officers = world.Officers.Select(p => p.OwnerId == 2 && (!hasTarget || p.Id != 4)
                ? p with { BaseAbilities = p.BaseAbilities with { Intelligence = 100 } } : p).ToArray()
        }, draw: _ => throw new InvalidOperationException("A single candidate needs no ordering draw."));

        Assert.Equal(expectedSubmissions, h.Run(AiWork.Alienate).Submitted);
        if (hasTarget)
            Assert.Equal(4, Assert.IsType<AlienateCommand>(Assert.Single(h.Commands)).TargetOfficerId);
        else
            Assert.Empty(h.Commands);
    }
}
