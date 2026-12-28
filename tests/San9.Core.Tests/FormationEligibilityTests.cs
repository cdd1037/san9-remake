using San9.Tests;
using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class FormationEligibilityTests
{
    private static readonly CommandContext Player = new("player");
    private const int RequiredTactic = 8000;

    private static MilitaryRulebook Military() => new(new(6, 1, [0, 0, 0, 0, 0, 0], [new(0, 1, null)],
        [new(10, 5, 0, 10000, 1, new(1, 1), TravelMode.Land),
         new(999, 5, 50, 10000, 1, new(1, 1), TravelMode.Land) { RequiredTacticId = RequiredTactic }],
        [new(1, new(2, 2), new(1, 1)), new(2, new(26, 2), new(1, 1))])
    { Tactics = [new(RequiredTactic, 4, TacticEffect.FormationTechnology, 0, 0, 0, false, false, [999])] });

    [Theory]
    [InlineData("none", false)]
    [InlineData("member", true)]
    [InlineData("force", true)]
    [InlineData("treasure", true)]
    [InlineData("nonmember", false)]
    [InlineData("buried", false)]
    public void DeploymentUsesOnlyCurrentForceAndParticipatingMembers(string grant, bool accepted)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 0) { LeaderId = 13, ProvidedTactics = grant == "force" ? [RequiredTactic] : [] }],
            [new(1, 1, 1000, 100, 100, 70, 0, 0, 100, 0, 100)],
            [new(13, 1, 1, new(60, 60, 60, 60), false) { Status = OfficerStatus.Ruler },
             new(11, 1, 1, new(70, 70, 70, 70), false)
                { LearnedTactics = grant == "member" ? [RequiredTactic] : [] },
             new(12, 1, 1, new(70, 70, 70, 70), false)
                { LearnedTactics = grant == "nonmember" ? [RequiredTactic] : [] }],
            treasures: [new(1, grant == "buried" ? new RegionTreasurePlacement(1) : new OfficerTreasurePlacement(grant == "nonmember" ? 12 : 11))],
            controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 13, new(1000, 10000)) { IsRoot = true }]);
        var treasures = new TreasureRulebook([new(1, default, 0)
            { TacticId = grant is "treasure" or "buried" or "nonmember" or "force" ? RequiredTactic : null }]);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, PersonnelRulebook.Empty, treasures, military: Military());
        var before = engine.Snapshot;
        var command = new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [11], 500, 999, new(MilitaryOrderKind.Move, new(8, 2), null));
        var result = engine.Execute(Player, command);
        Assert.Equal(accepted, result.Submission.Accepted);
        if (accepted)
        {
            var unit = Assert.Single(engine.Snapshot.Units);
            Assert.Equal(999, unit.FormationId);
            var confiscate = new ConfiscateTreasureCommand(Guid.NewGuid(), 1, 1, 1);
            var expected = grant == "treasure" ? CommandRejection.MissingFormationTactic : CommandRejection.None;
            Assert.Equal(expected, engine.GetPreparationEligibility(Player, confiscate));
            Assert.Equal(expected, engine.Execute(Player, confiscate).Submission.Rejection);
            Assert.Equal(expected == CommandRejection.None ? 13 : 11, Assert.Single(engine.Snapshot.Treasures).HolderId);
            Assert.Equal(unit, Assert.Single(engine.Snapshot.Units));
            Assert.Equal(before.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Money - 50, engine.Snapshot.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Money);
        }
        else
        {
            Assert.Equal(CommandRejection.MissingFormationTactic, result.Submission.Rejection);
            StateAssert.Equal(before, engine.Snapshot);
        }
    }

    private static (SimulationEngine Engine, SimulationRules Rules) DeployedRuler(bool learned)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 21 }],
            [new(1, 1, 1000, 100, 100, 70, 0, 0, 100, 0, 100), new(2, 2, 1000, 100, 100, 70, 0, 0, 100, 0, 100)],
            [new(11, 1, 1, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler, LearnedTactics = learned ? [RequiredTactic] : [] },
             new(12, 1, 1, new(60, 60, 60, 60), false),
             new(13, 1, 2, new(90, 90, 90, 90), false) { Status = OfficerStatus.Captive },
             new(21, 2, 2, new(60, 60, 60, 60), false) { Status = OfficerStatus.Ruler }],
            treasures: [new(1, new OfficerTreasurePlacement(11)), new(2, new OfficerTreasurePlacement(11)), new(3, new OfficerTreasurePlacement(11))],
            controls: [new("player", 1, ControllerKind.Player), new("other", 2, ControllerKind.Player)],
            corps: [new CorpsState(1, 1, 11, new(100, 10000)) { IsRoot = true }, new CorpsState(2, 2, 21, new(1000, 10000)) { IsRoot = true }]);
        var rules = new SimulationRules
        {
            Military = Military(), Personnel = new([new(1, new(2, 2)), new(2, new(26, 2))]),
            Treasures = new([new(1, default, 1) { TacticId = RequiredTactic }, new(2, default, 2), new(3, default, 3)])
        };
        var engine = new SimulationEngine(world, rules);
        Assert.True(engine.Execute(Player, new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [11], 500, 999,
            new(MilitaryOrderKind.Move, new(8, 2), null))).Submission.Accepted);
        return (engine, rules);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GiftCannotRemoveTheRulersOnlyFormationSource(bool learned)
    {
        var (engine, _) = DeployedRuler(learned);
        var before = engine.Snapshot;
        Assert.Equal(learned, engine.GetGiftTreasures(1).Contains(1));
        var gift = new GiftCommand(Guid.NewGuid(), 1, 1, 12, 2, new(GiftKind.Treasure, 0, 1));
        var expected = learned ? CommandRejection.None : CommandRejection.MissingFormationTactic;
        Assert.Equal(expected, engine.GetPreparationEligibility(Player, gift));
        Assert.Equal(expected, engine.Execute(Player, gift).Submission.Rejection);
        if (learned) Assert.Equal(12, engine.Snapshot.Treasures.Single(t => t.Id == 1).HolderId);
        else StateAssert.Equal(before, engine.Snapshot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegotiationSkipsProtectedTreasuresAndChecksExplicitDemands(bool learned)
    {
        var (engine, rules) = DeployedRuler(learned);
        var state = WorldState.Restore(engine.Snapshot).BeginMutation(rules.Abilities);
        int expected = learned ? 1 : 2;
        Assert.Equal(expected, PrisonerCompensation.Quote(state, 1, 12, 2, 13, rules).TreasureId);
        Assert.Equal(expected, AttackRequestDiplomacy.PaymentQuote(state, 1, 12, 2, 1, rules).TreasureId);

        Assert.True(engine.Execute(Player, new ReturnPrisonerCommand(Guid.NewGuid(), 1, 1, 12, 2, 13)).Submission.Accepted);
        engine.EndControl(Player);
        engine.EndControl(new("other"));
        engine.AdvanceXun();
        var prompt = engine.GetPendingResponse()!.Daily!;
        var offer = new CompensationOffer(CompensationKind.Treasure, 0, null, 1);
        Assert.Equal(learned, prompt.LegalOffers.Contains(offer));
        Assert.Contains(offer with { TreasureId = 3 }, prompt.LegalOffers);
        var before = engine.Snapshot;
        var demand = new RespondDailyTaskCommand(Guid.NewGuid(), 2, before.Simulation.NextSequence, prompt.TaskId, 0, true)
            { Offer = offer };
        Assert.Equal(learned, engine.Execute(new("other"), demand).Submission.Accepted);
        if (!learned) StateAssert.Equal(before, engine.Snapshot);
    }

    [Fact]
    public void MissingRequiredFieldAndNegativeRequirementAreRejected()
    {
        var formation = new FormationRule(1, 1, 0, 1000, 1, new(1, 1), TravelMode.Land) { RequiredTacticId = -1 };
        Assert.Throws<ArgumentException>(() => new MilitaryRulebook(new(1, 1, [0], [new(0, 1, null)], [formation], [])));
        var json = System.Text.Json.JsonSerializer.Serialize(formation);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node.Remove(nameof(FormationRule.RequiredTacticId));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<FormationRule>(node.ToJsonString()));
    }
}
