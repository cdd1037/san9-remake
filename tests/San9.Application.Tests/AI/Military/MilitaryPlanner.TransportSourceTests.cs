using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 0)]
    public void TransportAndSinglePersonFallbackRejectHostileTransit(bool hostile, bool fallback, int expected)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with
                { Id = 3, X = 3, Soldiers = fallback ? 5000u : 30000u, Kind = fallback ? SettlementKind.Facility : SettlementKind.City })
                .Append(content.Settlements[0] with { Id = 4, X = 2, OwnerId = hostile ? 2 : 1,
                    Soldiers = 0, Morale = 0, Kind = SettlementKind.Facility })
                .Append(content.Settlements[0] with { Id = 5, X = 17, Soldiers = 0, Morale = 0 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id is 2 or 3 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray(),
            CityConnections = [new(1, 2), new(2, 1), new(fallback ? 5 : 3, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = fallback ? 5 : 3, [4] = 2, [5] = 5 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4", [5] = "region.5" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1))).Add(new(4, new(12, 7), new(1, 1)))
                    .Add(new(5, new(87, 7), new(1, 1))),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 3 ? 3 : i % 20 == 2 ? 4 : i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(expected, h.Run(AiWork.Transport, 1).Submitted);
        if (expected > 0) Assert.IsType(fallback ? typeof(DeployUnitCommand) : typeof(TransportUnitCommand), Assert.Single(h.Commands));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void TransportUsesReadyRearSourceAndTheLeastAbleOfficer(int state, bool crossCorps)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { CorpsId = crossCorps ? 3 : s.CorpsId, Soldiers = 80000 } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 3, Soldiers = 30000 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id is 1 or 2 or 3 ? p with { State = p.State with { SettlementId = 3,
                BaseAbilities = p.State.Id == 3 ? new(10, 10, 10, 10) : p.State.BaseAbilities } } :
                p.State.Id == 4 && crossCorps ? p with { State = p.State with { Status = OfficerStatus.Governor } } : p).ToArray(),
            Information = content.Information with { Corps = crossCorps ? content.Information.Corps
                .Append(new(3, 1, 4, new(10000, 10000))).ToArray() : content.Information.Corps },
            CityConnections = [new(1, 2), new(2, 1), new(3, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1)) { Combat = new(10, 10, 10, 10, 50) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 3 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content, w =>
        {
            if (state == 0) return w;
            var enemy = EnemyArmy(w, target: 3);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 3 ? s with { ConfusionDaysRemaining = state == 1 ? 5 : 0 } : s).ToArray(),
                Units = [.. enemy.Units.Select(u => u with { Position = state == 2 ? new(18, 7) : u.Position })]
            };
        }, draw: _ => throw new InvalidOperationException("Transport must not draw"));
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.Transport);
        Assert.Equal(state == 0 ? 1 : 0, report.Submitted);
        if (state != 0)
        {
            Assert.Equal(0, report.Attempts);
            Assert.Empty(h.Commands);
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(1, command.DestinationId);
        Assert.Equal(new[] { 3 }, command.OfficerIds);
        Assert.Equal(10000u, command.Soldiers);
        Assert.Equal(20000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }

    [Theory]
    [InlineData(true, UnitCondition.Normal, 0)]
    [InlineData(false, UnitCondition.Normal, 1)]
    [InlineData(true, UnitCondition.Disguised, 1)]
    public void TransportBudgetExcludesOrdinaryConstructionButRetainsOtherConstruction(bool ordinary, UnitCondition condition, int deployed)
    {
        var content = WithConstruction(Fixture());
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Soldiers = 9000 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id is 2 or 3 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray(),
            CityConnections = [new(1, 2), new(2, 1), new(3, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 3 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4" },
            UnbuiltPlaces = [new(4, new(27, 12))],
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1)) { FacilityTypeId = 700 }),
                Facilities = content.Military.Facilities.Add(content.Military.Facilities[0] with { Id = 701 }),
                ConstructionSites = [new(4, new(27, 12), [700, 701])],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i == 45 ? 4 : i % 20 == 3 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { OrdinaryFacilityIds = [700] } }
        };
        var h = new Harness(content, w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 3 ? p with { SettlementId = null, UnitId = 900 } : p).ToImmutableArray(),
            Units = [new(900, 1, new(17, 12), 4000)
            {
                FormationId = 600, CorpsId = 1, ServicePlaceId = 3, Condition = condition, ConditionDaysRemaining = 2,
                Order = new(MilitaryOrderKind.Construct, null, null) { Construction = new(4, ordinary ? 700 : 701, new(27, 12), 3) },
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(3, BattleRank.Middle))
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });

        Assert.Equal(deployed, h.Run(AiWork.Transport, 1).Submitted);
        if (deployed > 0)
        {
            var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
            Assert.Equal(3, command.SettlementId);
            Assert.Equal(9000u, command.Soldiers);
        }
        else Assert.Empty(h.Commands);
    }

    [Fact]
    public void EmptyingANonCityTransportSourceUsesSinglePersonCombatFallback()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Soldiers = 5000, Kind = SettlementKind.Facility })
                .Append(content.Settlements[0] with { Id = 4, X = 17, Soldiers = 0, Morale = 0 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id == 2 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray(),
            CityConnections = [new(1, 2), new(2, 1), new(4, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 4, [4] = 4 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1))).Add(new(4, new(87, 7), new(1, 1))),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 3 ? 3 : i % 20 < 10 ? 1 : i % 20 > 16 ? 4 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content, draw: _ => throw new InvalidOperationException("Unexpected fallback draw"));
        Assert.Equal(1, h.Run(AiWork.Transport).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(5000u, command.Soldiers);
        Assert.Equal(new UnitPolicies(false, false, false, true), command.Policies);
        Assert.Equal(0u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }
}
