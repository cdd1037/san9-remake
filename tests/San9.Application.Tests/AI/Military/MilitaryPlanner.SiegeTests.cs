using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class SupportMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData("outpost", 0)]
    [InlineData("pass", 0)]
    [InlineData("city", 0)]
    [InlineData("limited", 4250)]
    [InlineData("busy", 0)]
    [InlineData("no-space", 6000)]
    [InlineData("cut-off", 6000)]
    [InlineData("relief", 1200)]
    [InlineData("last-city", 6000)]
    [InlineData("safe", 6000)]
    [InlineData("ranged-only", 6000)]
    [InlineData("closing", 0)]
    [InlineData("troops", 0)]
    public void EvacuationNeedsAnImminentLossAndASafeDestination(string scenario, int left)
    {
        var content = GarrisonFixture(SupportReliefFixture(3, facility: true));
        if (scenario == "pass") content = content with { AiPolicy = content.AiPolicy with
            { Military = content.AiPolicy.Military with { FortifiedFacilityIds = [700] } } };
        var military = content.Military!;
        if (scenario == "cut-off") military = military with
        {
            Places = military.Places.Select(p => p.Id == 2 ? p with
                { Attack = new(55, false), Combat = new(6000, 1, 1, 1, 50) } : p).ToImmutableArray()
        };
        var siege = military.Formations.Single(f => f.Id == 600);
        content = content with { Military = military with { Formations = military.Formations.Replace(siege,
            siege with { Attack = new(12, true) { RangedSiege = true }, Combat = new(10, 2, 300, 10, 10) }) } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            var attack = enemy.Units.Single() with
            {
                Position = new(scenario is "ranged-only" or "closing" ? 17 : 12, 7), FormationId = 600,
                Soldiers = scenario is "troops" or "relief" ? 20000u : 8000u
            };
            return enemy with
            {
                Officers = enemy.Officers.Select(o => scenario == "busy" && o.Id == 3 ? o with { Acted = true } : o).ToArray(),
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                {
                    Soldiers = scenario is "troops" or "relief" ? 1200u : 6000u,
                    Durability = scenario switch
                    {
                        "safe" or "troops" or "relief" => 900, "ranged-only" => 20, "closing" => 19, _ => 1
                    },
                    MaxDurability = 900,
                    Kind = scenario is "last-city" or "city" ? SettlementKind.City : SettlementKind.Facility
                } : s.Id == 3 ? s with
                {
                    SoldierCapacity = scenario switch { "no-space" => s.Soldiers, "limited" => s.Soldiers + 2000, _ => s.SoldierCapacity },
                    Wounded = scenario == "limited" ? 250u : 0u,
                    Kind = scenario == "last-city" ? SettlementKind.Facility : SettlementKind.City
                } : s).ToArray(),
                Units = scenario == "relief" ? [attack, new(901, 1, new(8, 7), 10000)
                    { FormationId = 400, Morale = 100, ServicePlaceId = 3, Order = new(MilitaryOrderKind.Return, null, 1) }] : [attack],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        h.Run(AiWork.Deploy);
        Assert.Equal(left, (int)h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        if (left is 6000 or 1200) return;
        var command = h.SingleDeployment();
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(3, command.Order.SettlementId);
        Assert.Equal(scenario == "busy" ? 2 : 3, command.OfficerIds.Length);
        if (scenario == "busy") Assert.DoesNotContain(3, command.OfficerIds);
        if (scenario == "limited") Assert.Equal(1750u, command.Soldiers);
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData(1, 6000, 20, 1, 6000, 1)]
    [InlineData(1, 23000, 20, 1, 20000, 1)]
    [InlineData(3, 27000, 20, 2, 27000, 3)]
    [InlineData(6, 6000, 20, 2, 6000, 6)]
    [InlineData(11, 6000, 20, 3, 6000, 11)]
    [InlineData(7, 6000, 1, 1, 6000, 5)]
    public void WithdrawalUsesAsManyOrdinaryTeamsAsNeeded(int officers, int soldiers, int limit,
        int teams, int saved, int rescued)
    {
        var basis = GarrisonFixture(SupportReliefFixture(officers, facility: true));
        var h = new Harness(basis, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                    { Soldiers = (uint)soldiers, Durability = 1, MaxDurability = 900 } : s).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(12, 7), FormationId = 600 }]
            };
        });
        var report = h.Run(AiWork.Deploy, limit);
        Assert.Equal(teams, report.Submitted);
        Assert.Equal(0, report.Rejected);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(orders, order =>
        {
            Assert.Equal(MilitaryOrderKind.Return, order.Order.Kind);
            Assert.Equal(3, order.Order.SettlementId);
            Assert.InRange(order.OfficerIds.Length, 1, 5);
            Assert.True(order.Soldiers > 0);
        });
        Assert.Equal(saved, orders.Sum(o => (long)o.Soldiers));
        Assert.Equal(rescued, orders.SelectMany(o => o.OfficerIds).Distinct().Count());
        Assert.Contains(1, orders[0].OfficerIds);
        Assert.Equal(soldiers - saved, (int)h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }

    [Fact]
    public void WithdrawalSplitsBetweenReceiversAfterAccountingForIncomingTroops()
    {
        var basis = GarrisonFixture(SupportReliefFixture(2, facility: true));
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 4, Y = 2, Soldiers = 1000 }],
            RegionCityIds = new(basis.RegionCityIds) { [4] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "region.4" },
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(4, new(7, 12), new(1, 1)) { FacilityTypeId = 700 })
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id switch
                {
                    1 => s with { Soldiers = 6000, Durability = 1, MaxDurability = 900 },
                    3 => s with { SoldierCapacity = s.Soldiers + 4500 },
                    4 => s with { SoldierCapacity = s.Soldiers + 2500 },
                    _ => s
                }).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(12, 7), FormationId = 600 },
                    new(901, 1, new(25, 7), 1000) { FormationId = 400, Morale = 100, ServicePlaceId = 4,
                        Order = new(MilitaryOrderKind.Return, null, 3) }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(2, h.Run(AiWork.Deploy).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToDictionary(c => c.Order.SettlementId!.Value);
        Assert.Equal(3500u, orders[3].Soldiers);
        Assert.Equal(2500u, orders[4].Soldiers);
        Assert.Equal(0u, h.Engine.GetSettlement(1)!.Soldiers);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(300, false)]
    public void OnlyEffectiveReturnFireJustifiesHoldingAnOtherwiseLostPost(int attack, bool withdraw)
    {
        var basis = GarrisonFixture(SupportReliefFixture(3, facility: true));
        var military = basis.Military!;
        var content = basis with
        {
            Military = military with
            {
                Places = military.Places.Select(p => p with
                    { Attack = new(6, false), Combat = new(attack, 1, 1, 1, 10) }).ToImmutableArray(),
                Formations = military.Formations.Select(f => f.Id == 600 ? f with
                    { Attack = new(12, true) { RangedSiege = true }, Combat = new(10, 2, 1, 10, 10) } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                    { Soldiers = 4800, Durability = 900, MaxDurability = 900 } : s).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(12, 7), FormationId = 600 }]
            };
        });
        h.Run(AiWork.Deploy);
        Assert.Equal(withdraw ? 0u : 4800u, h.Engine.GetSettlement(1)!.Soldiers);
    }

    private static ScenarioInitialState FailingGarrison()
    {
        var content = GarrisonFixture(SupportReliefFixture(3, facility: true));
        var military = content.Military!;
        var tower = military.Formations.Single(f => f.Id == 600);
        return content with { Military = military with { Formations = military.Formations.Replace(tower,
            tower with { Attack = new(12, true) { RangedSiege = true }, Combat = new(10, 2, 1, 10, 10) }) } };
    }

    [Theory]
    [InlineData(4800, 3200, 100, 1)] // Exactly 8000 soldiers still fall on day ten.
    [InlineData(4800, 3201, 100, 3)]
    [InlineData(4800, 3201, 10, 1)]  // A slower column has to pass the besieger.
    [InlineData(7862, 138, 100, 1)]
    [InlineData(7862, 139, 100, 3)]
    public void OnlyARescueThatCanCarryEnoughSoldiersPreventsEvacuation(uint garrison, uint capacity, int speed, int source)
    {
        var content = FailingGarrison();
        var map = content.Military!;
        var h = new Harness(content with { Military = map with
        {
            Formations = map.Formations.SetItem(0, map.Formations[0] with { MovementBudget = speed, SoldierCapacity = capacity })
        } }, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id switch
                {
                    1 => s with { Kind = SettlementKind.City, Soldiers = garrison, Durability = 900, MaxDurability = 900 },
                    3 => s with { Soldiers = 30000 },
                    _ => s
                }).ToArray(),
                Officers = enemy.Officers.Select(p => p.Id == 3 ? p with { SettlementId = 3 } : p).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(12, 7), FormationId = 600 }]
            };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(MilitaryOrderKind.Return, order.Order.Kind);
        Assert.Equal(source, order.SettlementId);
        Assert.Equal(capacity, order.Soldiers);
    }

    [Fact]
    public void AStrongerAttackerCanForceReliefEvenWhenOutnumbered()
    {
        var h = new Harness(SupportReliefFixture(2), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                    { Soldiers = 30000, Durability = 900, MaxDurability = 900 } :
                    s.Id == 3 ? s with { Soldiers = 40000 } : s).ToArray(),
                Officers = enemy.Officers.Select(p => p.Id == 1 ? p with { SettlementId = 3 } : p).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(2, 7) }]
            };
        });
        h.Run(AiWork.Deploy);
        var rescue = h.SingleDeployment();
        Assert.Equal(3, rescue.SettlementId);
        Assert.Equal(1, rescue.Order.SettlementId);
        Assert.Equal(MilitaryOrderKind.Return, rescue.Order.Kind);
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData(4800, true, 0, 0, true)]      // Day six, officers exposed
    [InlineData(4800, false, 0, 0, false)]    // No captor in reach
    [InlineData(4800, true, 1000, 0, true)]   // Prompt but insufficient relief
    [InlineData(4800, true, 4000, 0, false)]  // Holds through the next order phase
    [InlineData(4800, true, 4000, 6, true)]   // Same-day relief is unsafe
    [InlineData(4800, true, 4000, 8, true)]   // Reinforcements too late
    [InlineData(8000, true, 0, 0, true)]      // Day ten still precedes the next orders
    [InlineData(8001, true, 0, 0, false)]
    public void EvacuationComparesTheWholeOrderInterval(int garrison, bool close, int relief, int wait, bool withdraw)
    {
        var h = new Harness(FailingGarrison(), w =>
        {
            var enemy = EnemyArmy(w);
            var attack = enemy.Units.Single() with { Position = new(close ? 12 : 17, 7), FormationId = 600 };
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                    { Soldiers = (uint)garrison, Durability = 900, MaxDurability = 900 } : s).ToArray(),
                Units = relief == 0 ? [attack] : [attack, new(901, 1, new(8, 7), (uint)relief)
                    { FormationId = 400, Morale = 100, ServicePlaceId = 3, DepartureDaysRemaining = wait,
                        Order = new(MilitaryOrderKind.Return, null, 1) }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        h.Run(AiWork.Deploy);
        if (!withdraw)
        {
            Assert.Empty(h.Commands);
            return;
        }
        Assert.Equal(relief == 0 ? 1 : 2, h.Commands.Count);
        var command = Assert.IsType<DeployUnitCommand>(h.Commands[0]);
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Contains(1, command.OfficerIds);
        if (relief > 0)
        {
            var redirected = Assert.IsType<OrderUnitCommand>(h.Commands[1]);
            Assert.Equal(901, redirected.UnitId);
            Assert.Equal(MilitaryOrderKind.Return, redirected.Order.Kind);
            Assert.Equal(3, redirected.Order.SettlementId);
        }
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void AStrongGarrisonCanTradeMoreFavorablyInsideTheWalls(bool canReply, int expected)
    {
        var content = Fixture();
        var military = content.Military!;
        content = content with { Military = military with
        {
            Places = military.Places.Select(p => p with { Attack = canReply ? new(12, false) : null,
                Combat = new(10, 1, 1, 30, 10) }).ToImmutableArray(),
            Formations = military.Formations.SetItem(0, military.Formations[0] with { Combat = new(50, 5, 1, 10, 10) })
        } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = [enemy.Units.Single() with { Position = new(17, 7) }],
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 22000, Durability = 900, MaxDurability = 900 } : s).ToArray()
            };
        });
        Assert.Equal(expected, h.Run(AiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData(10, 2)]
    [InlineData(300, 1)]
    public void FocusOnlyAddsASecondTeamWhenTheFirstCannotFinishTheTower(int attack, int teams)
    {
        var content = GarrisonFixture(Fixture());
        var military = content.Military!;
        content = content with { Military = military with { Formations = military.Formations.SetItem(0,
            military.Formations[0] with { Combat = new(attack, 5, 1, 10, 10) }) } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = [enemy.Units.Single() with { Position = new(17, 7), FormationId = 600, Soldiers = 10000 }] };
        });
        Assert.Equal(teams, h.Run(AiWork.Deploy).Submitted);
        Assert.All(h.Commands, c => Assert.Equal(900, Assert.IsType<DeployUnitCommand>(c).Order.UnitId));
    }

    [Theory]
    [InlineData(20, 901)]
    [InlineData(900, 900)]
    public void AProjectedBreachCanOutrankATowerBeforeTheFinalThird(int walls, int target)
    {
        var basis = GarrisonFixture(Fixture());
        var military = basis.Military!;
        var content = basis with
        {
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.Ram, 601) } },
            Military = military with
            {
                Formations = military.Formations.Add(military.Formations[0] with { Id = 601, Combat = new(1, 1, 300, 1, 10) })
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            var tower = enemy.Units.Single() with { Position = new(17, 7), FormationId = 600, Soldiers = 10000 };
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1
                    ? s with { Durability = walls, MaxDurability = walls } : s).ToArray(),
                Units = [tower, tower with { Id = 901, FormationId = 601, Position = new(12, 7),
                    CommanderId = null, MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        h.Run(AiWork.Deploy, 1);
        Assert.Equal(target, h.SingleDeployment().Order.UnitId);
    }

    [Fact]
    public void AHeavyCatapultAlreadyInRangeOutranksASmallDistantTower()
    {
        var basis = GarrisonFixture(Fixture(2));
        var map = basis.Military!;
        var h = new Harness(basis with
        {
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.Catapult, 601) } },
            Military = map with { Formations = map.Formations
                .SetItem(2, map.Formations[2] with { MovementBudget = 3, Combat = new(10, 40, 10, 7, 50) })
                .Add(map.Formations[0] with { Id = 601, Combat = new(15, 20, 20, 6, 50),
                    Attack = new(15, true) { RangedSiege = true } }) }
        }, w =>
        {
            var enemy = EnemyArmy(w);
            var near = enemy.Units.Single() with { Position = new(17, 7), FormationId = 601 };
            var far = near with { Id = 901, FormationId = 600, Position = new(57, 7), DepartureDaysRemaining = 2,
                Soldiers = 1000, CommanderId = null, MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty };
            return enemy with { Units = [far, near], Simulation = enemy.Simulation with { NextUnitId = 902 } };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(900, h.SingleDeployment().Order.UnitId);
    }

    [Theory]
    [InlineData(16999, 6000, 0)]
    [InlineData(17000, 6000, 5000)]
    [InlineData(17000, 20000, 0)]
    [InlineData(19000, 20000, 7000)]
    public void ALocalSortieUsesTheSurplusAndTheRemainingThreat(uint soldiers, uint threat, uint expected)
    {
        var h = new Harness(Fixture(2), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } : s).ToArray(),
                Units = [enemy.Units.Single() with { Soldiers = threat, Position = new(37, 7) }]
            };
        });
        Assert.Equal(expected == 0 ? 0 : 1, h.Run(AiWork.Deploy, 1).Submitted);
        if (expected > 0) Assert.Equal(expected, h.SingleDeployment().Soldiers);
    }

    [Fact]
    public void LocalInterceptionTracksTheAttackerWithoutAnIntermediateStop()
    {
        var h = new Harness(Fixture(), w => EnemyArmy(w));
        h.Run(AiWork.Deploy, 1);
        var command = h.SingleDeployment();
        Assert.Equal(900, command.Order.UnitId);
        Assert.Null(command.Waypoint);
    }
}
