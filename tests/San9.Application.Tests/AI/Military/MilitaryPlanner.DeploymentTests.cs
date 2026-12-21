using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefensiveDeploymentAllowsEngagementButExcludesConfusedSource(bool confused)
    {
        var content = Fixture(4);
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = confused ? 5 : 0 } : s).ToArray(),
                Units = [.. enemy.Units.Select(u => u with { Position = new(8, 7) })]
            };
        });
        Assert.Contains(1, MilitaryEngagementQuery.Capture(h.Engine.Snapshot, new(content.Military!)).Settlements);
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.Deploy, 1);
        Assert.Equal(confused ? 0 : 1, report.Submitted);
        if (confused)
        {
            Assert.Equal(0, report.Attempts);
            Assert.Empty(h.Commands);
            StateAssert.Equal(before, h.Engine.Snapshot);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void AttackDefenseCountsOnlyServiceTroopsBeforeTheirFirstDailyCycle(bool advanced, bool entered, bool commanded)
    {
        var content = Fixture();
        content = content with
        {
            AiPolicy = content.AiPolicy with { Advanced = advanced },
            Settlements = content.Settlements.Select(s => s with { Soldiers = s.Id == 1 ? 40000u : 20000u }).ToArray()
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with { HasEnteredDailyCycle = entered,
                CommandedThisXun = commanded, DepartureDaysRemaining = 9,
                Order = new(MilitaryOrderKind.Move, new(57, 7), null) }).ToImmutableArray() };
        });

        Assert.Equal(entered ? 1 : 0, h.Run(AiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void DeploymentResponseUsesDailyCycleHistoryInsteadOfTheCommandMarker(bool advanced, bool entered, bool expected)
    {
        var content = Fixture(4);
        content = content with { AiPolicy = content.AiPolicy with { Advanced = advanced } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with
                { HasEnteredDailyCycle = entered, CommandedThisXun = true }).ToImmutableArray() };
        });

        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Deploy, 1).Submitted);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void DeploymentObstacleGateBelongsToTheDefensiveGroup(bool defending, bool obstacle, bool expected)
    {
        var content = WithConstruction(Fixture());
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[1] with
                { Id = 4, OwnerId = null, X = 7, Kind = SettlementKind.Facility, Soldiers = 0, Morale = 0 }).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [4] = 2 },
            RegionNameKeys = new(content.RegionNameKeys) { [4] = "region.4" },
            Military = content.Military! with
            {
                Facilities = content.Military.Facilities.Add(content.Military.Facilities[0] with { Id = 701 }),
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 701 }).ToImmutableArray()
                    .Add(new(4, new(37, 7), new(1, 1)) { FacilityTypeId = obstacle ? 700 : 701 }),
                RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 is >= 6 and <= 8 ? (int?)4 : id).ToImmutableArray()
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { RouteObstacleFacilityIds = [700] } }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = enemy.Units.Select(u => u with { ServicePlaceId = 4,
                    FormationId = defending ? 400 : 600,
                    Order = defending ? u.Order : EnemyConstruction() }).ToImmutableArray()
            };
        });
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Deploy, 1).Submitted);
    }

    [Fact]
    public void DefensiveApproachCanCrossEnemyTerritoryWithoutCrossingTheEnemyBuilding()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[1] with
                { Id = 3, X = 7, Y = 2, Kind = SettlementKind.Facility, Soldiers = 0, Morale = 0 }).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [3] = 2 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(37, 12), new(1, 1))),
                RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 is >= 4 and <= 8 ? (int?)3 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(900, h.SingleDeployment().Order.UnitId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeploymentCanReachBuildersAcrossUnbuiltRegions(bool bordering)
    {
        var content = WithConstruction(Fixture()) with { CityConnections = [] };
        // Column 9 used to put territories 1 and 2 in direct contact despite the empty city tables.
        if (!bordering)
            content = content with { Military = content.Military! with
                { RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 == 9 ? 3 : id).ToImmutableArray() } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with
                { FormationId = 600, Order = EnemyConstruction() }).ToImmutableArray() };
        });
        var report = h.Run(AiWork.Deploy);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(900, h.SingleDeployment().Order.UnitId);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void DeploymentRequiresTwoAvailablePeopleButAllowsASingleCommander(int people, bool defending)
    {
        var content = Fixture(people);
        if (!defending) content = WithConstruction(content);
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 20000 } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with
            {
                Position = new(17, 7),
                FormationId = defending ? u.FormationId : 600,
                Order = defending ? u.Order : EnemyConstruction()
            }).ToImmutableArray() };
        });

        var report = h.Run(AiWork.Deploy, 1);

        Assert.True(report.Submitted == (people >= 2 ? 1 : 0), report.ToString());
        if (people < 2)
        {
            Assert.Empty(h.Commands);
            return;
        }
        var command = h.SingleDeployment();
        Assert.Equal(Enumerable.Range(1, people - 1), command.OfficerIds);
        Assert.Equal(defending ? 8000u : 10000u, command.Soldiers);
        Assert.Equal(MilitaryOrderKind.AttackUnit, command.Order.Kind);
        Assert.Equal(900, command.Order.UnitId);
        Assert.Equal(new UnitPolicies(false, false, true, true), command.Policies);
        Assert.Equal(20000u - command.Soldiers, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(900, h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1).Order!.UnitId);
    }

    [Theory]
    [InlineData(MilitaryOrderKind.Move, false)]
    [InlineData(MilitaryOrderKind.Return, false)]
    [InlineData(MilitaryOrderKind.Transport, false)]
    [InlineData(MilitaryOrderKind.AttackUnit, false)]
    [InlineData(MilitaryOrderKind.AttackSettlement, false)]
    [InlineData(MilitaryOrderKind.Construct, true)]
    public void UnthreatenedSourceOnlyInterceptsEnemyConstruction(MilitaryOrderKind kind, bool expected)
    {
        var content = WithConstruction(Fixture());
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            var order = kind switch
            {
                MilitaryOrderKind.Move => new(kind, new(67, 7), null),
                MilitaryOrderKind.AttackUnit => new(kind, null, null) { UnitId = 901 },
                MilitaryOrderKind.Construct => EnemyConstruction(),
                _ => new MilitaryOrder(kind, null, 2)
            };
            return enemy with
            {
                Units = enemy.Units.Select(u => u with { Order = order,
                    FormationId = kind == MilitaryOrderKind.Construct ? 600 : kind == MilitaryOrderKind.Transport ? 500 : 400 }).ToImmutableArray()
                    .Add(new(901, 1, new(37, 7), 1000) { FormationId = 400, Order = new(MilitaryOrderKind.Move, new(37, 7), null) }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });

        var report = h.Run(AiWork.Deploy, 1);
        Assert.True(report.Submitted == (expected ? 1 : 0), report.ToString());
        if (expected)
        {
            var command = h.SingleDeployment();
            Assert.Equal(MilitaryOrderKind.AttackUnit, command.Order.Kind);
            Assert.Equal(900, command.Order.UnitId);
        }
        else Assert.Empty(h.Commands);
    }

    [Fact]
    public void SimultaneousAttackersLeaveRoomForTheNextCommanderAndAResident()
    {
        var h = new Harness(Fixture(5), w =>
        {
            var enemy = EnemyArmy(w);
            var first = enemy.Units.Single() with { Soldiers = 10000 };
            return enemy with
            {
                Units = [first, first with { Id = 901, Position = new(32, 7),
                    CommanderId = null, MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty }],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(2, h.Run(AiWork.Deploy, 2).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([1, 2], orders.Select(o => o.OfficerIds[0]));
        Assert.Equal([900, 901], orders.Select(o => o.Order.UnitId!.Value).Order());
        Assert.All(orders, order => Assert.Equal(2, order.OfficerIds.Length));
        Assert.Single(h.Engine.Snapshot.Officers, p => p.SettlementId == 1 && p.IsServing);
    }

    [Fact]
    public void ThreatenedSourceDoesNotReplaceItsAttackerWithANearerPassingEnemy()
    {
        var h = new Harness(Fixture(), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = enemy.Units.ToImmutableArray().Add(new(901, 2, new(17, 7), 20000)
                    { FormationId = 400, Order = new(MilitaryOrderKind.Move, new(67, 7), null) }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });

        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(900, h.SingleDeployment().Order.UnitId);
    }

    [Theory]
    [InlineData(true, 8000u)]
    [InlineData(false, 10000u)]
    public void FriendlyReturnDoesNotConsumeTheEnemyApproachReserve(bool defending, uint soldiers)
    {
        var content = WithConstruction(Fixture(4));
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 20000 } : s).ToArray() };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = enemy.Units.Select(u => u with { Position = new(17, 7),
                    FormationId = defending ? 400 : 600, Order = defending ? u.Order : EnemyConstruction() }).ToImmutableArray()
                    .Add(new(901, 1, new(22, 7), 1000) { FormationId = 400, ServicePlaceId = 2,
                        Order = new(MilitaryOrderKind.Return, null, 1) }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });

        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(soldiers, h.SingleDeployment().Soldiers);
    }

    [Fact]
    public void DeploymentUsesTargetCombatWaitOnceWithoutChangingForeignOrders()
    {
        var a = new Harness(Fixture(), w => EnemyArmy(w, 8));
        var b = new Harness(Fixture(), w => EnemyArmy(w, 9));
        var target = a.Engine.Snapshot.Units.Single();
        Assert.Equal(1, a.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(1, b.Run(AiWork.Deploy, 1).Submitted);
        var first = a.SingleDeployment();
        var second = b.SingleDeployment();
        Assert.Equal(first.DepartureDelayDays + 1, second.DepartureDelayDays);
        Assert.Equal(target, a.Engine.Snapshot.Units.Single(u => u.Id == 900));
        Assert.Equal(20000u, first.Soldiers);
    }

    [Theory]
    [InlineData(57, 2, 600)]
    [InlineData(57, 3, null)]
    [InlineData(12, 0, 400)]
    public void SiegeInterceptionLeavesImmediatelyWithinTheUsualWindow(int x, int enemyWait, int? expected)
    {
        var basis = Fixture(2);
        var map = basis.Military!;
        var policy = basis.AiPolicy.Military;
        var field = map.Formations[0] with { MovementBudget = 5, Combat = new(13, 10, 10, 12, 50) };
        var content = basis with
        {
            Military = map with { Formations = map.Formations.SetItem(0, field)
                .Add(field with { Id = 600, MovementBudget = 10, Combat = new(13, 10, 10, 11, 50) })
                .Add(field with { Id = 700, MovementBudget = 3, Attack = new(5, true) }) },
            AiPolicy = basis.AiPolicy with { Military = policy with { Formations = policy.Formations.Add(AiFormationRole.SiegeTower, 700) } }
        };
        // The distant tower takes 17 days to approach. At firing range a faster
        // formation can no longer buy an early strike and loses on defense.
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, enemyWait);
            return enemy with { Units = [enemy.Units[0] with { FormationId = 700, Position = new(x, 7) }] };
        });

        Assert.Equal(expected.HasValue ? 1 : 0, h.Run(AiWork.Deploy, 1).Submitted);
        if (expected is null) return;
        var command = h.SingleDeployment();
        Assert.Equal(0, command.DepartureDelayDays);
        Assert.Equal(expected, command.FormationId);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public void ASeaborneTowerOnlyTriggersEarlyInterceptionWhenItWillLand(int shore, bool immediate)
    {
        var basis = WithNavalFormations(Fixture(2));
        var map = basis.Military!;
        var policy = basis.AiPolicy.Military;
        var tower = map.Formations[0] with { Id = 700, MovementBudget = 3, Attack = new(5, true) };
        var h = new Harness(basis with
        {
            Military = map with
            {
                TerrainIds = map.TerrainIds.Select((id, i) => i % 20 >= shore ? 1 : id).ToImmutableArray(),
                Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }],
                Formations = map.Formations.Add(tower).Select(f => f.Id == 800
                    ? f with { MovementBudget = 3, Attack = new(5, true) } : f).ToImmutableArray()
            },
            AiPolicy = basis.AiPolicy with { Military = policy with { Formations = policy.Formations.Add(AiFormationRole.SiegeTower, 700) } }
        }, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = [enemy.Units[0] with { FormationId = 700, NavalFormationId = 800 }] };
        });

        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(immediate, h.SingleDeployment().DepartureDelayDays == 0);
    }

    [Theory]
    [InlineData(6, 700)]
    [InlineData(7, 400)]
    public void InterceptingABuilderIncludesTheWaitAfterSelectingTheFormation(int wait, int formation)
    {
        var basis = WithConstruction(Fixture(2));
        var map = basis.Military!;
        var policy = basis.AiPolicy.Military;
        var content = basis with
        {
            Military = map with { Formations = map.Formations.Add(map.Formations[0] with { Id = 700, MovementBudget = 4 }) },
            AiPolicy = basis.AiPolicy with { Military = policy with { Formations = policy.Formations.SetItem(AiFormationRole.Defense, 700) } }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, wait);
            return enemy with { Units = [enemy.Units[0] with { FormationId = 600, Order = EnemyConstruction() }] };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(wait, command.DepartureDelayDays);
        Assert.Equal(formation, command.FormationId);
    }

    [Fact]
    public void DeploymentRejectsFormationCapacityBelowItsOwnMinimum()
    {
        var content = Fixture();
        content = content with { Military = content.Military! with
        {
            Formations = content.Military.Formations.Select(f => f with { SoldierCapacity = 4999 }).ToImmutableArray()
        } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = enemy.Units.Select(u => u with { Soldiers = 7000 }).ToImmutableArray() };
        });
        Assert.Equal(0, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Empty(h.Commands);
    }
}
