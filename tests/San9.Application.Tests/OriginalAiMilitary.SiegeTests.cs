using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData("outpost", 0)]
    [InlineData("pass", 3000)]
    [InlineData("no-space", 6000)]
    [InlineData("relief", 1200)]
    [InlineData("last-city", 6000)]
    [InlineData("safe", 6000)]
    [InlineData("ranged-only", 6000)]
    [InlineData("troops", 0)]
    public void EvacuationNeedsAnImminentLossAndASafeDestination(string scenario, int left)
    {
        var content = GarrisonFixture(SupportReliefFixture(3, facility: true));
        if (scenario == "pass") content = content with { OriginalAi = content.OriginalAi with
            { Military = content.OriginalAi.Military with { FortifiedFacilityIds = [700] } } };
        var military = content.Military!;
        var siege = military.Formations.Single(f => f.Id == 600);
        content = content with { Military = military with { Formations = military.Formations.Replace(siege,
            siege with { Attack = new(12, true) { RangedSiege = true }, Combat = new(10, 2, 300, 10, 10) }) } };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            var attack = enemy.Units.Single() with
            {
                Position = new(scenario == "ranged-only" ? 17 : 12, 7), FormationId = 600,
                Soldiers = scenario is "troops" or "relief" ? 20000u : 8000u
            };
            return enemy with
            {
                // The lower-leadership strategist is more exposed to capture than officer 2.
                Officers = enemy.Officers.Select(o => scenario == "pass" && o.Id == 3
                    ? o with { BaseAbilities = new(40, 95, 70, 60) } : o).ToArray(),
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with
                {
                    Soldiers = scenario is "troops" or "relief" ? 1200u : 6000u,
                    Durability = scenario is "safe" or "troops" or "relief" ? 900 : 1, MaxDurability = 900,
                    Kind = scenario == "last-city" ? SettlementKind.City : SettlementKind.Facility
                } : s.Id == 3 ? s with
                {
                    SoldierCapacity = scenario == "no-space" ? s.Soldiers : s.SoldierCapacity,
                    Kind = scenario == "last-city" ? SettlementKind.Facility : SettlementKind.City
                } : s).ToArray(),
                Units = scenario == "relief" ? [attack, new(901, 1, new(8, 7), 10000)
                    { FormationId = 400, Morale = 100, ServicePlaceId = 3, Order = new(MilitaryOrderKind.Return, null, 1) }] : [attack],
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        h.Run(OriginalAiWork.Deploy);
        Assert.Equal(left, (int)h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        if (left is 6000 or 1200) return;
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(3, command.Order.SettlementId);
        Assert.Equal(left == 0 ? 3 : 2, command.OfficerIds.Length);
        if (scenario == "pass")
        {
            Assert.Contains(3, command.OfficerIds);
            Assert.DoesNotContain(2, command.OfficerIds);
        }
        Assert.Equal(0, h.Run(OriginalAiWork.Deploy).Submitted);
    }

    [Theory]
    [InlineData(4800, true, 0, 0, true)]      // Day six, officers exposed
    [InlineData(4800, false, 0, 0, false)]    // No captor in reach
    [InlineData(4800, true, 4000, 0, false)]  // Holds through the next order phase
    [InlineData(4800, true, 4000, 6, true)]   // Same-day relief is unsafe
    [InlineData(4800, true, 4000, 8, true)]   // Reinforcements too late
    [InlineData(8000, true, 0, 0, true)]      // Day ten still precedes the next orders
    [InlineData(8001, true, 0, 0, false)]
    public void EvacuationComparesTheWholeOrderInterval(int garrison, bool close, int relief, int wait, bool withdraw)
    {
        var content = GarrisonFixture(SupportReliefFixture(3, facility: true));
        var military = content.Military!;
        var tower = military.Formations.Single(f => f.Id == 600);
        content = content with { Military = military with { Formations = military.Formations.Replace(tower,
            tower with { Attack = new(12, true) { RangedSiege = true }, Combat = new(10, 2, 1, 10, 10) }) } };
        var h = new Harness(content, w =>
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
        h.Run(OriginalAiWork.Deploy);
        if (!withdraw)
        {
            Assert.Empty(h.Commands);
            return;
        }
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Contains(1, command.OfficerIds);
        Assert.Equal(0, h.Run(OriginalAiWork.Deploy).Submitted);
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
        Assert.Equal(expected, h.Run(OriginalAiWork.Deploy).Submitted);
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
        Assert.Equal(teams, h.Run(OriginalAiWork.Deploy).Submitted);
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
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with
                { Formations = basis.OriginalAi.Military.Formations.Add(OriginalAiFormationRole.Ram, 601) } },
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
        h.Run(OriginalAiWork.Deploy, 1);
        Assert.Equal(target, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.UnitId);
    }

    [Fact]
    public void EarlyInterceptionUsesAFriendlyPointOnTheIncomingRoute()
    {
        var h = new Harness(Fixture(), w => EnemyArmy(w));
        h.Run(OriginalAiWork.Deploy, 1);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(900, command.Order.UnitId);
        Assert.True(command.Waypoint is { X: > 12 and < 50, Y: 7 }, command.Waypoint?.ToString());
    }
}
