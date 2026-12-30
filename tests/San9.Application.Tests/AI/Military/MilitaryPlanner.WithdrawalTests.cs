using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData("alone", true)]
    [InlineData("siege", true)]
    [InlineData("elephant", true)]
    [InlineData("support", false)]
    [InlineData("late", true)]
    [InlineData("detour", true)]
    [InlineData("new", false)]
    [InlineData("ordered", false)]
    [InlineData("aggressive", false)]
    [InlineData("breach", false)]
    [InlineData("safe-siege", false)]
    [InlineData("full-home", false)]
    [InlineData("nearby", true)]
    public void OnlyStrandedAndBadlyOutmatchedAttacksWithdraw(string scenario, bool shouldReturn)
    {
        var basis = WaveFixture(4, 20420, aggressive: scenario == "aggressive");
        if (scenario == "nearby")
            basis = basis with
            {
                Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 7, Soldiers = 1000 }],
                RegionCityIds = new(basis.RegionCityIds) { [3] = 1 },
                RegionNameKeys = new(basis.RegionNameKeys) { [3] = "region.3" },
                Military = basis.Military! with
                    { Places = basis.Military.Places.Add(basis.Military.Places[0] with { Id = 3, Position = new(37, 7) }) }
            };
        var content = basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with { Id = 600, MovementBudget = 1 }) } };
        if (scenario is "siege" or "elephant")
        {
            var roles = content.AiPolicy.Military.Formations.SetItem(AiFormationRole.March, 700)
                .SetItem(scenario == "siege" ? AiFormationRole.SiegeTower : AiFormationRole.Elephant, 400);
            content = content with
            {
                AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { Formations = roles } },
                Military = content.Military with { Formations = content.Military.Formations.Add(
                    content.Military.Formations[0] with { Id = 700, MovementBudget = 20, DeploymentCost = 0 }) }
            };
        }
        var h = new Harness(content, w =>
        {
            var unit = new UnitState(900, 1, new(scenario == "safe-siege" ? 66 : 57, 7), 6767)
            {
                FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 1, Morale = 80, Wounded = 2802,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                HasEnteredDailyCycle = scenario != "new", CommandedThisXun = scenario == "ordered",
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            };
            var support = unit with
            {
                Id = 901, Position = new(47, 7), FormationId = scenario == "late" ? 600 : 400, CommanderId = 3,
                Waypoint = scenario == "detour" ? new(2, 7) : null,
                DepartureDaysRemaining = scenario == "detour" ? 9 : 0,
                Soldiers = 12000, Wounded = 0,
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(3, BattleRank.Middle))
            };
            bool second = scenario is "support" or "late" or "detour";
            return w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 2 && scenario == "breach" ? s with { Durability = 1 }
                    : s.Id == 1 && scenario == "full-home" ? s with { Soldiers = s.SoldierCapacity } : s).ToArray(),
                Officers = w.Officers.Select(p => p.Id == 2 || p.Id == 3 && second
                    ? p with { UnitId = p.Id == 2 ? 900 : 901, SettlementId = null } : p).ToArray(),
                Units = second ? [unit, support] : [unit], Simulation = w.Simulation with { NextUnitId = 902 }
            };
        });
        var before = h.Engine.Snapshot;
        var result = h.Run(AiWork.Retreat);
        Assert.Equal(shouldReturn ? 1 : 0, result.Submitted);
        if (!shouldReturn)
        {
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var command = Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(900, command.UnitId);
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(scenario == "nearby" ? 3 : 1, command.Order.SettlementId);
        var returning = h.Engine.Snapshot.Units.Single(u => u.Id == 900);
        Assert.Equal(1, returning.ServicePlaceId);
        Assert.Equal(scenario == "siege", command.MarchRetreat);
        Assert.Equal(scenario == "siege" ? 700 : 400, returning.FormationId);
        Assert.Equal(6767u, returning.Soldiers);
        Assert.Equal(2802u, returning.Wounded);
    }

    [Theory]
    [InlineData(1, true, 15000, 0, 700)]
    [InlineData(1, false, 15000, 0, 0)]
    [InlineData(4, false, 15000, 7, 400)] // Return on day 12, before the projected loss on day 13.
    [InlineData(3, false, 15000, 7, 0)]
    [InlineData(1, true, 5000, 0, 0)]
    [InlineData(4, true, 15000, 7, 700, 9)] // Day 12 relief must not displace a day 3 recall.
    [InlineData(4, true, 15000, 7, 0, 6)]
    [InlineData(4, false, 15000, 7, 0, 9)] // No duplicate day 12 relief.
    public void AThreatenedCityRecallsAnAssaultColumnOnlyIfItCanReturnInTime(
        int speed, bool siege, uint attackers, int delay, int returningFormation, int? reliefDelay = null)
    {
        var basis = WaveFixture(4, 10000);
        var march = basis.Military!.Formations[0] with { Id = 700, MovementBudget = 20, DeploymentCost = 0 };
        var roles = basis.AiPolicy.Military.Formations.SetItem(AiFormationRole.March, march.Id);
        if (siege) roles = roles.SetItem(AiFormationRole.SiegeTower, 400);
        var content = basis with
        {
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { Formations = roles } },
            Military = basis.Military with { Formations = [.. basis.Military.Formations.Select(f =>
                f.Id == 400 ? f with { MovementBudget = speed } : f), march] },
            Settlements = basis.Settlements.Select(s => s with { Soldiers = 10000 }).ToArray()
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, delay).Units.Single() with { Soldiers = attackers, FormationId = march.Id };
            var column = MilitaryScenario.Column(901, 2, 57, 12000, new(MilitaryOrderKind.AttackSettlement, null, 2));
            if (reliefDelay is not int wait) return MilitaryScenario.WithUnits(w, enemy, column);
            var relief = MilitaryScenario.Column(902, 3, 52, 6000, new(MilitaryOrderKind.Return, null, 1))
                with { FormationId = march.Id, DepartureDaysRemaining = wait };
            return MilitaryScenario.WithUnits(w, enemy, column, relief);
        });
        Assert.Equal(returningFormation == 0 ? 0 : 1, h.Run(AiWork.Retreat).Submitted);
        if (returningFormation == 0) return;
        var recall = Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(MilitaryOrderKind.Return, recall.Order.Kind);
        Assert.Equal(1, recall.Order.SettlementId);
        Assert.Equal(siege, recall.MarchRetreat);
        Assert.Equal(returningFormation, h.Engine.Snapshot.Units.Single(u => u.Id == 901).FormationId);
    }

    [Fact]
    public void CoveringAnIncomingAttackTakesPriorityOverARecallToTheSameCity()
    {
        var h = new Harness(Fixture(4), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 5000 } : s).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(37, 7) }, new(901, 1, new(17, 7), 18000)
                {
                    FormationId = 400, CorpsId = 1, ServicePlaceId = 1, Morale = 100,
                    Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 }
                }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(0, h.Run(AiWork.Retreat).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(2, true, 1)]
    [InlineData(3, true, 0)]
    [InlineData(3, false, 1)]
    public void RetreatPressureBlockageUsesTheApproachingForceAndActualBuildingFootprint(int buildingOwner, bool crossing, int expected)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Append(new(3, "third", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 8000 } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 17, Soldiers = 20000 })
                .Append(content.Settlements[0] with { Id = 4, X = 5, Y = crossing ? 1 : 2, OwnerId = buildingOwner,
                    Soldiers = 0, Morale = 0 })
                .Append(content.Settlements[0] with { Id = 5, X = 19, OwnerId = 3, Soldiers = 0, Morale = 0 }).ToArray(),
            Officers = content.Officers.Append(new("third", new(101, 3, 5, new(30, 30, 30, 30), false)
                { Status = OfficerStatus.Ruler, BirthYear = 160 })).ToArray(),
            Information = content.Information with
            {
                Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray(),
                Relations = [new(1, 2, 80), new(1, 3, 80), new(2, 3, 0)]
            },
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 4, [5] = 5 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4", [5] = "region.5" },
            Military = content.Military! with
            {
                Formations = content.Military.Formations.Select(f => f with { MovementBudget = 20 }).ToImmutableArray(),
                BlockedCells = crossing ? [new(5, 0), new(5, 2)] : [],
                Places = content.Military.Places.Add(new(3, new(87, 7), new(1, 1)))
                    .Add(new(4, new(27, crossing ? 7 : 12), new(1, 1))).Add(new(5, new(97, 7), new(1, 1))),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 19 ? 5 : i % 20 is >= 4 and <= 6 ? 4 : i % 20 >= 16 ? 3 :
                    i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Officers = enemy.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 901 } : p).ToImmutableArray(),
                Units = enemy.Units.Select(u => u with { Position = new(47, 7) }).ToImmutableArray().Add(new(901, 1, new(17, 7), 5000)
                {
                    FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 3, Morale = 100,
                    Order = new(MilitaryOrderKind.Move, new(17, 7), null), MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
                }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(expected, h.Run(AiWork.Retreat, 1).Submitted);
        if (expected > 0)
        {
            var command = Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands));
            Assert.Equal(901, command.UnitId);
            Assert.Equal(1, command.Order.SettlementId);
        }
        else Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(UnitCondition.Normal, true)]
    [InlineData(UnitCondition.HighSpirits, true)]
    [InlineData(UnitCondition.Confused, false)]
    [InlineData(UnitCondition.Disguised, false)]
    [InlineData(UnitCondition.NoFormation, false)]
    [InlineData(UnitCondition.Routed, false)]
    [InlineData(UnitCondition.Normal, false, true, true)]
    [InlineData(UnitCondition.Normal, true, true, false)]
    public void StrategicRecallUsesItsOwnConditionGate(UnitCondition condition, bool expected,
        bool assisted = false, bool commanded = true)
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 5000 } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {

                Officers = enemy.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 901 } : p).ToImmutableArray(),
                Units = enemy.Units.ToImmutableArray().Add(new(901, 1, new(17, 7), 5000)
                {
                    FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 1, Morale = 100, CommandedThisXun = commanded,
                    Condition = condition, ConditionDaysRemaining = 2, HighSpiritsMoralePenaltyPending = condition == UnitCondition.HighSpirits,
                    Order = new(MilitaryOrderKind.Move, new(47, 7), null),
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
                }),
                Simulation = enemy.Simulation with { NextUnitId = 902, Controls = enemy.Simulation.Controls.Select(c => c.ForceId == 1 ? c with { Kind = assisted ? ControllerKind.Player : ControllerKind.Automatic } : c).ToImmutableArray() }
            };
        }, automaticContext: true);

        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Retreat, 1).Submitted);
        if (expected)
        {
            Assert.Equal(901, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
            var recalled = Assert.Single(h.Engine.Snapshot.Units, u => u.Id == 901);
            Assert.Equal(MilitaryOrderKind.Return, recalled.Order!.Kind);
            Assert.Equal(1, recalled.Order.SettlementId);
            Assert.Equal(condition, recalled.Condition);
            Assert.Equal(2, recalled.ConditionDaysRemaining);
            Assert.Equal(condition == UnitCondition.HighSpirits, recalled.HighSpiritsMoralePenaltyPending);
        }
        else Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(9999, ControllerKind.Automatic, "ai:2", 1)]
    [InlineData(10000, ControllerKind.Automatic, "ai:2", 0)]
    [InlineData(9999, ControllerKind.Player, "player", 0)]
    [InlineData(9999, ControllerKind.Player, "custom-player", 0)]
    [InlineData(9999, ControllerKind.Automatic, "player", 1)]
    public void BarbarianRetreatFallsBackToMainBuildingWhileEngaged(uint garrison, ControllerKind targetKind,
        string targetController, int recalled)
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = garrison } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Forces = enemy.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = true } : f).ToImmutableArray(),
                Officers = enemy.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 901 } : p).ToImmutableArray(),
                Units = enemy.Units.ToImmutableArray().Add(new(901, 1, new(17, 7), 5000) { FormationId = 400, CommanderId = 2, Morale = 100,
                    CorpsId = 1, ServicePlaceId = 1, EngagementTargetId = 900,
                    Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle)) }),
                Simulation = enemy.Simulation with
                {
                    NextUnitId = 902,
                    Controls = enemy.Simulation.Controls.Select(c => c.ForceId == 2
                        ? c with { Kind = targetKind, ControllerId = targetController } : c).ToImmutableArray()
                }
            };
        });
        Assert.Equal(recalled, h.Run(AiWork.Retreat).Submitted);
        if (recalled > 0) Assert.Equal(901, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
    }

    [Theory]
    [InlineData(14000, 4000, 1)]
    [InlineData(15000, 0, 0)]
    [InlineData(14000, 4000, 1, false)]
    [InlineData(15000, 0, 0, false)]
    public void OnlyReturningActiveTroopsCanFillTheGarrisonDeficit(uint soldiers, uint wounded, int recalled, bool visible = true)
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 5000 } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            enemy = enemy with { Units = enemy.Units.Select(u => u with { Position = new(37, 7) }).ToImmutableArray() };
            return enemy with
            {
                Officers = enemy.Officers.Select(p => p.Id is 2 or 3 ? p with { SettlementId = null, UnitId = p.Id + 900 } : p).ToImmutableArray(),
                Units = enemy.Units.ToImmutableArray().Add(new(902, 1, new(17, 7), soldiers) { FormationId = 400, CommanderId = 2, Morale = 100,
                    CorpsId = 1, ServicePlaceId = 1, Wounded = wounded, Order = new(MilitaryOrderKind.Return, null, 1),
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle)) })
                    .Add(new(903, 1, new(22, 7), 5000) { FormationId = 400, CommanderId = 3, Morale = 100, CorpsId = 1,
                        Order = new(MilitaryOrderKind.Move, new(47, 7), null),
                        MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(3, BattleRank.Middle)) }),
                Simulation = enemy.Simulation with { NextUnitId = 904, OtherForceOrdersVisible = visible }
            };
        });
        Assert.Equal(recalled, h.Run(AiWork.Retreat).Submitted);
        if (recalled > 0) Assert.Equal(903, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).UnitId);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void DistantRecallUsesActualEngagementInsteadOfTemporaryTargetPresence(bool attacked, bool temporaryTarget, bool expected)
    {
        var content = Fixture();
        content = content with { Military = content.Military! with
            { Formations = content.Military.Formations.Select(f => f with { MovementBudget = 5 }).ToImmutableArray() } };
        var h = new Harness(content, w => w with
        {
            Units = [new(900, 1, new(87, 7), 5000)
                { FormationId = 400, ServicePlaceId = 1, Morale = 100,
                    Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 902 },
                    EngagementTargetId = temporaryTarget ? 902 : null },
                new(901, 2, new(86, 7), 5000)
                { FormationId = 400, ServicePlaceId = 2, Morale = 100, Order = attacked
                    ? new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 }
                    : new(MilitaryOrderKind.Move, new(86, 7), null) },
                new(902, 2, new(47, 7), 5000)
                { FormationId = 400, ServicePlaceId = 2, Morale = 100, Order = new(MilitaryOrderKind.Move, new(47, 7), null) }],
            Simulation = w.Simulation with { NextUnitId = 903 }
        });
        // The distant own target is outside its attack range; an incoming attacker can still engage it.
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Retreat, 1).Submitted);
    }

    [Fact]
    public void RetreatDoesNotSearchRoutesForUnitsOutsideAllRecallGroups()
    {
        var h = new Harness(Fixture(), w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 901 } : p).ToArray(),
            Units = [new(901, 1, new(17, 7), 5000) { FormationId = 400, CommanderId = 2, Morale = 100,
                CorpsId = 1, ServicePlaceId = 1, Order = new(MilitaryOrderKind.Move, new(47, 7), null),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle)) }],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        var report = h.Run(AiWork.Retreat);
        Assert.Equal(0, report.PathQueries);
        Assert.Equal(0, report.Submitted);
        Assert.Empty(h.Commands);
    }
}
