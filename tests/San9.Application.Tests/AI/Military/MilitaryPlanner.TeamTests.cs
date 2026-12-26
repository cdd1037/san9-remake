using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{

    [Theory]
    [InlineData(8, 100, 700, true)]
    [InlineData(14, 100, 700, true)]
    [InlineData(1, 100, 700, false)]
    [InlineData(8, 100000, 650, false)] // The ship still has to be paid for.
    public void OnlyAnActualSiegeFormationNeedsItsSpecialist(int provider, int cost, int formation, bool recruit)
    {
        var basis = AssaultFixture(0);
        var h = new Harness(basis with
        {
            Officers = Fixture(Math.Max(8, provider)).Officers.Select(o => o with { State = o.State with
                { LearnedTactics = o.State.Id == provider ? [7001, 8000] : [7000, 7001] } }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = basis.Military.Tactics.Add(new(8000, 5, TacticEffect.FormationTechnology, 0, 0, 0, false, false, [700])),
                Formations = basis.Military.Formations.Select(f => f.Id == 700
                    ? f with { RequiredTacticId = 8000, DeploymentCost = cost } : f).ToImmutableArray()
            }
        });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(formation, command.FormationId);
        Assert.Equal(recruit, command.OfficerIds.Skip(1).Contains(provider));
        Assert.Equal(5, command.OfficerIds.Length);
        Assert.Equal(1, command.OfficerIds[0]);
    }

    [Theory]
    [InlineData(true, false, 7011)]
    [InlineData(false, false, 7010)]
    [InlineData(true, true, 7010)]
    public void SiegeOnlyReplacesSupportWhenTheEntireTeamLacksAnAttack(bool compatible, bool control, int expected)
    {
        var basis = Fixture(3);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o with { State = o.State with
                { LearnedTactics = o.State.Id == 1 ? [7010, 7011, 7012] : control ? [7013] : [] } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with { Tactics = new(15, 2, [], []) }),
                Tactics = [new(7010, 8, TacticEffect.Heal, 19, 1, 0, true, false, [400]),
                    new(7011, 8, TacticEffect.Sorcery, 12, 1, 0, true, true, compatible ? [400] : [500]),
                    new(7012, 1, TacticEffect.Martial, 30, 1, 0, true, true, [400]) { ContactRange = 1 },
                    new(7013, 7, TacticEffect.Confusion, 10, 1, 0, true, true, [400])]
            }
        });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(expected, command.Tactics[1]);
        if (control) Assert.Equal(7013, command.Tactics[2]);
    }

    [Theory]
    [InlineData(AiWork.Attack, 79, 71, false, 2)]
    [InlineData(AiWork.Attack, 79, 45, false, 1)]
    [InlineData(AiWork.Attack, 65, 63, false, 2)]
    [InlineData(AiWork.Attack, 79, 71, true, 1)]
    [InlineData(AiWork.Deploy, 79, 71, false, 1)]
    [InlineData(AiWork.Deploy, 99, 71, false, 2, true)]
    public void FrontRankBalancesUsableTacticsWithDuelRisk(AiWork work, int strongest, int archer, bool control, int front,
        bool injured = false)
    {
        var basis = Fixture(4);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o with { State = o.State with
            {
                Injury = injured && o.State.Id == 1 ? 1 : 0,
                BaseAbilities = o.State.BaseAbilities with { War = o.State.Id == 1 ? strongest : archer },
                LearnedTactics = o.State.Id == 1 ? control ? [7010] : [] : [7011]
            } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with
                {
                    Tactics = new(15, 2, [3], []),
                    Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front, BattleRank.Middle, BattleRank.Middle,
                        BattleRank.Rear, BattleRank.Rear])
                }),
                Tactics = [new(7010, 7, TacticEffect.Confusion, 10, 1, 0, true, true, [400]),
                    new(7011, 3, TacticEffect.Martial, 13, 1, 0, true, true, [400])]
            }
        }, w => work == AiWork.Deploy ? EnemyArmy(w) : w);
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(3, command.OfficerIds.Length);
        Assert.Equal(front, command.Positions.SingleOrDefault(p => p.Value.Rank == BattleRank.Front).Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondHealerDoesNotCrowdOutTheOnlyArcher(bool injuredHealer)
    {
        var basis = Fixture(4);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o with { State = o.State with
            {
                Injury = injuredHealer && o.State.Id == 1 ? 2 : 0,
                LearnedTactics = o.State.Id switch { 1 when injuredHealer => [7010], 2 or 3 => [7010], 4 => [7011], _ => [] }
            } }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 8, TacticEffect.Heal, 19, 1, 0, true, false, [400]),
                    new(7011, 3, TacticEffect.Martial, 13, 1, 0, true, true, [400])]
            }
        });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Single(order.Tactics, p => p.Key != 1 && p.Value == 7010);
        if (injuredHealer) Assert.Equal(7010, order.Tactics[1]);
        Assert.Equal(7011, order.Tactics.GetValueOrDefault(4));
    }

    [Theory]
    [InlineData(30, 400)]
    [InlineData(100, 600)]
    public void TheSameInterceptionValuesProtectionAgainstAStrongerAttacker(int leadership, int formation)
    {
        var basis = Fixture(2);
        var map = basis.Military!;
        var offensive = map.Formations[0] with { Combat = new(15, 10, 10, 10, 10) };
        var defensive = offensive with { Id = 600, MovementBudget = 5, Combat = new(9, 10, 10, 15, 10) };
        var content = basis with { Military = map with
            { Formations = map.Formations.SetItem(0, offensive).Add(defensive) } };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w);
            return world with { Officers = world.Officers.Select(p => p.Id == 100
                ? p with { BaseAbilities = p.BaseAbilities with { Leadership = leadership } } : p).ToArray() };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(formation, h.SingleDeployment().FormationId);
    }

    [Theory]
    [InlineData(9, 600, 7011)]
    [InlineData(22, 700, 7010)]
    public void CompareFullyEquippedFieldTeamsBeforeCommittingToATactic(int cavalryPower, int expected, int tactic)
    {
        var basis = Fixture(2);
        var map = basis.Military!;
        var field = map.Formations[0] with { Combat = new(13, 10, 10, 12, 10) };
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with
                { LearnedTactics = [7010, 7011] } } : o).ToArray(),
            Military = map with
            {
                Formations = map.Formations.SetItem(0, field)
                    .Add(field with { Id = 600, Tactics = new(15, 2, [3], []) })
                    .Add(field with { Id = 700, Tactics = new(15, 2, [1], []) }),
                Tactics = [new(7010, 1, TacticEffect.Martial, cavalryPower, 1, 0, true, false, [400, 600, 700]),
                    new(7011, 3, TacticEffect.Martial, 15, 1, 0, true, true, [400, 600, 700])]
            },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.Crossbow, 600)
                    .Add(AiFormationRole.Cavalry, 700).Add(AiFormationRole.MixedRanged, 400) } }
        }, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(expected, order.FormationId);
        Assert.Equal(tactic, order.Tactics[1]);
    }

    [Theory]
    [InlineData(0, 6, 600)]
    [InlineData(1, 6, 700)]
    [InlineData(0, 2, 700)]
    public void DuelRiskUsesTheHealthyOpposingFront(int injury, int people, int formation)
    {
        var basis = Fixture(people);
        var map = basis.Military!;
        var field = map.Formations[0] with
        {
            Positions = San9.Tests.FormationTestData.Layout([BattleRank.Front, BattleRank.Middle, BattleRank.Middle,
                BattleRank.Rear, BattleRank.Rear]), Combat = new(13, 10, 10, 12, 10)
        };
        var h = new Harness(basis with
        {
            Military = map with
            {
                Formations = map.Formations.SetItem(0, field).Add(map.Formations[0] with { Id = 600, Combat = field.Combat })
                    .Add(field with { Id = 700, DoublesDuelChance = true, Combat = new(14, 10, 10, 12, 10) })
            },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.Cavalry, 700) } }
        }, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Officers = enemy.Officers.Select(p => p.Id == 100 ? p with { Injury = injury,
                    BaseAbilities = p.BaseAbilities with { War = 110 } } : p with { BaseAbilities = p.BaseAbilities with { War = 80 } }).ToArray(),
                Units = [enemy.Units[0] with { MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty.Add(100, field.Positions[0]) }]
            };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(formation, order.FormationId);
        if (people == 2) Assert.DoesNotContain(order.Positions.Values, p => p.Rank == BattleRank.Front);
    }

    [Theory]
    [InlineData(45, 7001)] // Favored ranged attack: 20 x 2 x 1.25.
    [InlineData(55, 7100)]
    public void AFollowUpEscortCanKeepTheVersatileOfficerWhenAnotherDeputyCanOperateTheTower(int meleePower, int expected)
    {
        var basis = AssaultFixture(0, defenders: 20000);
        var map = basis.Military!;
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o with { State = o.State with
                { LearnedTactics = o.State.Id switch { 3 => [7001, 7100, 8000], 4 => [7001, 8000], _ => [] } } }).ToArray(),
            Military = map with
            {
                Tactics = map.Tactics.Add(new(8000, 5, TacticEffect.FormationTechnology, 0, 0, 0, false, false, [700]))
                    .Add(new(7100, 1, TacticEffect.Martial, meleePower, 1, 0, true, true, [650]) { ContactRange = 5 }),
                Formations = map.Formations.Select(f => f.Id == 700 ? f with { RequiredTacticId = 8000 } : f).ToImmutableArray()
            }
        }, w => w with { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 500, MaxDurability = 500 } : s).ToArray() });
        Assert.Equal(2, h.Run(AiWork.Attack, 2).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([700, 650], orders.Select(c => c.FormationId));
        Assert.Contains(4, orders[0].OfficerIds);
        Assert.Contains(3, orders[1].OfficerIds);
        Assert.Equal(7001, orders[0].Tactics[4]);
        Assert.Equal(expected, orders[1].Tactics[3]);
        Assert.Equal([1, 2], orders.Select(c => c.OfficerIds[0]));
    }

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
        Assert.Equal(2, h.Run(AiWork.Attack, 2).Submitted);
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
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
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
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[1]);
    }

    [Fact]
    public void AFieldOnlyAttackDoesNotBreakATieBetweenSiegeDeputies()
    {
        var basis = Fixture(3);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o.State.Id == 3
                ? o with { State = o.State with { LearnedTactics = [7010] } } : o).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7010, 0, TacticEffect.Martial, 30, 1, 0, true, false, [400])]
            }
        });
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(new[] { 1, 2 }, h.SingleDeployment().OfficerIds);
    }

    [Theory]
    [InlineData(6, 700, false, 7011)]
    [InlineData(13, 600, false, 7010)]
    [InlineData(13, 600, true, 7011)]
    public void AWaterCrossingOnlyUsesTheShipBonusAtWaterContact(int waterEnd, int land, bool landOnly, int expected)
    {
        var basis = AssaultFixture(waterEnd);
        ImmutableArray<int> formations = landOnly ? [600, 700] : [600, 700, 801];
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7010, 7011] } }).ToArray(),
            Military = basis.Military! with
            {
                // The favored category must outweigh the stronger alternative in either environment.
                Tactics = [new(7010, 2, TacticEffect.Martial, landOnly ? 15 : 11, 9, 0, true, !landOnly, formations),
                    new(7011, 3, TacticEffect.Martial, 13, 9, 0, true, !landOnly, formations)],
                Formations = basis.Military.Formations.Select(f => f.Id is 600 or 700 or 801
                    ? f with { Tactics = new(15, 2, f.Id == 801 ? [2] : [3], []) } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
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
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(4, command.OfficerIds.Length);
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
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[1]);
    }
}
