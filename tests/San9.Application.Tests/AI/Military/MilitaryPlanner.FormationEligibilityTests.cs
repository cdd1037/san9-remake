using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests
{
    [Theory]
    [InlineData(AiWork.Attack, false)]
    [InlineData(AiWork.Deploy, false)]
    [InlineData(AiWork.FulfillRequest, false)]
    [InlineData(AiWork.Attack, true)]
    [InlineData(AiWork.Deploy, true)]
    [InlineData(AiWork.FulfillRequest, true)]
    public void BarbarianSortieUsesDeclaredShipRequirementIndependentlyOfTacticCompatibility(
        AiWork work, bool requiresTechnology)
    {
        var content = WithNavalFormations(Fixture(4), false);
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with
            {
                IsBarbarian = true,
                FormationGrants = [new(400, FormationGrantCondition.Barbarian), new(801, FormationGrantCondition.Barbarian)]
            } : f).ToArray(),
            Military = content.Military! with
            {
                Formations = content.Military.Formations.Select(f => f.Id is 400 or 801 ? f with
                {
                    IsCommon = false,
                    RequiredTacticId = f.Id == 801 && requiresTechnology ? 8000 : null
                } : f).ToImmutableArray(),
                Tactics = [new(8000, 4, TacticEffect.FormationTechnology, 0, 0, 0, false, false, [801])]
            }
        };
        content = WithFormationRequest(content, work);
        var h = new Harness(content, world =>
        {
            world = WithFormationRequest(world, work);
            world = world with
            {
                Forces = world.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = true } : f).ToImmutableArray()
            };
            return work == AiWork.Deploy ? EnemyArmy(world) : world;
        });
        Assert.All(h.Engine.Snapshot.Officers, p => Assert.DoesNotContain(8000, p.LearnedTactics));
        var report = h.Run(work, 1);
        Assert.Equal(requiresTechnology ? 0 : 1, report.Submitted);
        if (requiresTechnology)
        {
            Assert.Empty(h.Commands);
            Assert.Equal(1, report.EmptyPlans);
            return;
        }
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(801, command.NavalFormationId);
        Assert.Equal(801, h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1).NavalFormationId);
    }

    [Theory]
    [InlineData(AiWork.Attack, true)]
    [InlineData(AiWork.Deploy, true)]
    [InlineData(AiWork.FulfillRequest, true)]
    [InlineData(AiWork.Attack, false)]
    [InlineData(AiWork.Deploy, false)]
    [InlineData(AiWork.FulfillRequest, false)]
    public void LowWarBarbarianDeploymentStartsAtTheFrontWhileOrdinaryDeploymentKeepsItsOffset(
        AiWork work, bool barbarian)
    {
        var content = Fixture(2);
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1
                ? f with { IsBarbarian = barbarian, FormationGrants = barbarian ? [new(400, FormationGrantCondition.Barbarian)] : [] } : f).ToArray(),
            Officers = content.Officers.Select(p => p.State.OwnerId == 1 ? p with
            {
                State = p.State with
                {
                    BaseAbilities = p.State.BaseAbilities with { War = p.State.Id == 1 ? 18 : 46 }
                }
            } : p).ToArray(),
            Military = content.Military! with
            {
                Facilities = work == AiWork.FulfillRequest
                    ? [new(701, 0, 500, new(1, 1), 0, false, true, true, 500000, null, null, null, [])]
                    : content.Military.Facilities,
                Places = work == AiWork.FulfillRequest
                    ? content.Military.Places.Select(p => p with { FacilityTypeId = 701 }).ToImmutableArray()
                    : content.Military.Places,
                Formations = content.Military.Formations.Select(f => f.Id == 400 ? f with
                {
                    IsCommon = !barbarian,
                    Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front, BattleRank.Front, BattleRank.Middle, BattleRank.Rear, BattleRank.Rear])
                } : f).ToImmutableArray()
            }
        };
        content = WithFormationRequest(content, work);
        var h = new Harness(content, w =>
        {
            w = WithFormationRequest(w, work);
            w = w with
            {
                Forces = w.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = barbarian } : f).ToImmutableArray()
            };
            return work == AiWork.Deploy ? EnemyArmy(w) : w;
        });
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(1, Assert.Single(command.OfficerIds));
        Assert.Equal(400, command.FormationId);
        var expected = barbarian ? BattleRank.Front : BattleRank.Rear;
        Assert.Equal(expected, command.Positions[1].Rank);
        Assert.Equal(expected, h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1).MemberPositions[1].Rank);
    }

    [Theory]
    [InlineData(AiWork.Attack, UnitCondition.Normal, true)]
    [InlineData(AiWork.Attack, UnitCondition.NoFormation, true)]
    [InlineData(AiWork.Attack, UnitCondition.Confused, true)]
    [InlineData(AiWork.Attack, UnitCondition.HighSpirits, true)]
    [InlineData(AiWork.Attack, UnitCondition.Routed, false)]
    [InlineData(AiWork.Attack, UnitCondition.Disguised, false)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.Normal, true)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.NoFormation, true)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.Confused, true)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.HighSpirits, true)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.Routed, false)]
    [InlineData(AiWork.FulfillRequest, UnitCondition.Disguised, false)]
    public void SiegeFormationSelectionUsesTheExistingUnitsNominalFormationAndAttackEligibility(
        AiWork work, UnitCondition condition, bool eligible)
    {
        var content = WithNavalFormations(Fixture(), false, true);
        var land = content.Military!.Formations[0];
        content = content with
        {
            Military = content.Military with { Formations = content.Military.Formations
                .Add(land with { Id = 600, Combat = new(1, 1, 1, 1, 10) }) },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with
                { Formations = content.AiPolicy.Military.Formations.Add(AiFormationRole.Ram, 600) } }
        };
        content = WithFormationRequest(content, work);
        Harness Host(bool includeExistingUnit, List<int> draws) => new(content, w =>
        {
            w = WithFormationRequest(w, work);
            return w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 100 } : s).ToArray(),
                Units = includeExistingUnit
                    ? [new(900, 2, new(62, 7), 1000) { FormationId = 600, NavalFormationId = 800,
                        ServicePlaceId = 2, Condition = condition, HasEnteredDailyCycle = true,
                        Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }]
                    : [],
                Simulation = w.Simulation with { NextUnitId = 901 }
            };
        }, maximum => { draws.Add(maximum); return 0; });
        var baselineDraws = new List<int>();
        var baseline = Host(false, baselineDraws);
        Assert.Equal(1, baseline.Run(work, 1).Submitted);
        Assert.Equal(400, Assert.IsType<DeployUnitCommand>(Assert.Single(baseline.Commands)).FormationId);
        var draws = new List<int>();
        var h = Host(true, draws);
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        int expected = eligible ? 600 : 400;
        Assert.Equal(expected, command.FormationId);
        Assert.Equal(expected, h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1).FormationId);
        Assert.Equal(baselineDraws, draws.Take(baselineDraws.Count));
        Assert.Equal(eligible ? new[] { 100 } : Array.Empty<int>(), draws.Skip(baselineDraws.Count));
    }
}
