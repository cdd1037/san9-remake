using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Personnel;

public sealed partial class PersonnelPlannerTests
{
    private static ScenarioInitialState TreasureFixture(params (int Holder, TreasureDefinition[] Items)[] groups)
    {
        var content = Fixture();
        return content with
        {
            Information = content.Information with
            {
                Treasures = groups.SelectMany(g => g.Items).ToArray(),
                TreasureStates = groups.SelectMany(g => g.Items.Select(t =>
                    new TreasureState(t.Id, new OfficerTreasurePlacement(g.Holder)))).ToArray()
            }
        };
    }

    private static TreasureDefinition Book(int id, int intelligence, int loyalty = 3) => new(id, $"book.{id}", 0, loyalty, null)
        { AbilityBonuses = new(0, intelligence, 0, 0), RetentionGroup = TreasureRetentionGroup.Intelligence };

    private static int NoTreasureDraw(int _) => throw new InvalidOperationException("Subordinate transfers must not draw.");

    [Fact]
    public void GrantRetainsBestGiftAndSkipsOverloadedRecipient()
    {
        var content = TreasureFixture((1, [new(901, "small", 0, 5, null), new(902, "gift", 0, 10, null),
                new(903, "kept", 0, 30, null)]),
            (2, Enumerable.Range(910, 5).Select(id => Book(id, 1)).ToArray()));
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3
                ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 70 : 80) } : o).ToArray()
        };
        var h = new Harness(content, NoTreasureDraw);
        Assert.Equal(1, h.Run(AiWork.GrantTreasure).Submitted);
        var grant = Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands));
        Assert.Equal((902, 3), (grant.TreasureId, grant.OfficerId));
        var selfish = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { Righteousness = 5, Ambition = 11 } } : o).ToArray()
        });
        Assert.Equal(AiWorkEnd.PreparationFailed, selfish.Run(AiWork.GrantTreasure).End);
    }

    [Theory]
    [InlineData(80, false, 1)]
    [InlineData(100, false, 0)]
    [InlineData(80, true, 0)]
    public void GrantChecksNetAbilityGainAndKeepsLastMount(int loyalty, bool betterBook, int expected)
    {
        var content = TreasureFixture((1, [new(900, "mount", 0, 20, null) { EscapeMount = true },
            new(901, "kept", 0, 30, null), Book(902, 5, 10), Book(903, 8, 10)]),
            (3, betterBook ? [Book(904, 7)] : []));
        var h = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3
                ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 70 : loyalty) } : o).ToArray()
        }, NoTreasureDraw);
        Assert.Equal(expected, h.Run(AiWork.GrantTreasure).Submitted);
        if (expected == 0) return;
        var grant = Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands));
        Assert.Equal((902, 3), (grant.TreasureId, grant.OfficerId));
    }

    [Theory]
    [InlineData(90, false, false, 0)]
    [InlineData(95, false, false, 1)]
    [InlineData(95, true, false, 0)]
    [InlineData(95, false, true, 0)]
    public void UniqueTacticNeedsBetterUserWithoutWastingPrimaryBonus(int war, bool equipped, bool book, int expected)
    {
        var content = TreasureFixture((1, [
            new(900, "tactic", 0, 20, 1) { AbilityBonuses = book ? new(0, 5, 0, 0) : default },
            new(901, "kept", 0, 30, null), new(902, "reserved", 0, 5, null) { AutomaticDiplomacyOfferAllowed = false }]));
        var h = new Harness(content with
        {
            Military = new(3, 3, [0, 0, 0, 0, 0, 0, 0, 0, 0], [new(0, 1, null)], [],
                [new(1, content.Settlements[0].Position, new(1, 1)), new(2, content.Settlements[1].Position, new(1, 1))])
                { Tactics = [new(1, 0, TacticEffect.Martial, 10, 1, 0, true, false, [])] },
            Officers = content.Officers.Select(o => o.State.Id switch
            {
                1 when equipped => o with { State = o.State with { EquippedTacticId = 1 } },
                2 => o with { State = o.State.WithLoyalty(1, 70) with { BaseAbilities = new(war, 60, 100, 70) } },
                _ => o
            }).ToArray()
        });
        Assert.Equal(expected, h.Run(AiWork.GrantTreasure).Submitted);
    }

    [Theory]
    [InlineData(4, 3, false, false, 44)] // Two rewards of three exactly cover the loss.
    [InlineData(5, 3, false, false, 50)]
    [InlineData(4, 0, false, false, 50)]
    [InlineData(4, 3, true, false, 50)]
    [InlineData(4, 3, false, true, 50)]
    public void ConfiscationProtectsUsefulEquipmentAndLimitsLoyaltyLoss(int bonus, int retained,
        bool onlyMount, bool onlyTactic, int expectedLoyalty)
    {
        var content = TreasureFixture((2, [Book(901, retained) with { FavoredOwnerIds = [2] },
            Book(902, 2, bonus) with { TacticId = onlyTactic ? 1 : null, EscapeMount = onlyMount }]));
        var h = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 2
                ? o with { State = o.State.WithLoyalty(1, 50) with { Righteousness = 13 } } : o).ToArray()
        }, NoTreasureDraw);
        Assert.Equal(expectedLoyalty < 50 ? 1 : 0, h.Run(AiWork.ConfiscateTreasure).Submitted);
        Assert.Equal(expectedLoyalty, h.Engine.Snapshot.Officers.Single(o => o.Id == 2).Loyalty);
    }

    [Fact]
    public void FieldCommanderKeepsEvenSpareEquipment()
    {
        var h = DeployedOfficer(1000, loyalty: 50, scenario: TreasureFixture((3, [Book(901, 5), Book(902, 2)])));
        Assert.Equal(0, h.Run(AiWork.ConfiscateTreasure).Submitted);
    }

    [Theory]
    [InlineData(69, 80, 0)] // Only a loyalty gift would fit. Do not take it.
    [InlineData(70, 100, 1)] // Reserve the less costly book without granting it now.
    public void SpareEquipmentNeedsAUseButDoesNotTriggerAFullLoyaltyGrant(int intelligence, int loyalty, int expected)
    {
        var content = TreasureFixture((1, [Book(900, 8), new(901, "kept", 0, 10, null)]),
            (2, [Book(902, 5), Book(903, 1, 4), Book(904, 2), new(905, "gift", 0, 1, null)]));
        var h = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State.WithLoyalty(1, 50) },
                3 => o with { State = o.State.WithLoyalty(1, loyalty) with { BaseAbilities = new(60, intelligence, 60, 60) } },
                _ => o
            }).ToArray()
        }, NoTreasureDraw);
        Assert.Equal(expected, h.Run(AiWork.ConfiscateTreasure).Submitted);
        if (expected == 1) Assert.Equal(904, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
        Assert.Equal(0, h.Run(AiWork.GrantTreasure).Submitted);
    }

    [Theory]
    [InlineData(19, 60, false, true)]
    [InlineData(20, 60, false, false)]
    [InlineData(19, 61, false, false)]
    [InlineData(100, 60, true, true)]
    public void CaptiveConfiscationUsesRelationshipBandAndRecruitingLoyalty(int relation, int loyalty, bool unaffiliated, bool eligible)
    {
        var content = TreasureFixture((5, [new(901, "small", 0, 10, null), new(902, "kept", 0, 20, null)]));
        var h = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(1, loyalty) with
                { OwnerId = unaffiliated ? null : 2, Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray(),
            Information = content.Information with { Relations = [new(1, 2, relation)] }
        });
        Assert.Equal(eligible ? 1 : 0, h.Run(AiWork.ConfiscateTreasure).Submitted);
        if (eligible) Assert.Equal(901, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
    }
}
