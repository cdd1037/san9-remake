using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(MilitaryOrderKind.AttackUnit, true, 1)]
    [InlineData(MilitaryOrderKind.AttackUnit, false, 0)]
    [InlineData(MilitaryOrderKind.Move, true, 1)]
    [InlineData(MilitaryOrderKind.Move, false, 0)]
    [InlineData(MilitaryOrderKind.AttackSettlement, true, 1)]
    [InlineData(MilitaryOrderKind.Return, true, 0)]
    [InlineData(MilitaryOrderKind.Transport, true, 0)]
    public void RouteProjectionPreservesTaskKindAndRequiresActualBuildingCrossing(MilitaryOrderKind kind, bool crossing, int expected)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { X = 7, Y = crossing ? 1 : 2, Soldiers = 20000 } : s)
                // Keep the crossing test independent of a retreat to a second city.
                .Append(content.Settlements[0] with { Id = 3, X = 3, Kind = SettlementKind.Facility, Soldiers = 0, Morale = 0 }).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [3] = 1 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            Military = content.Military! with
            {
                BlockedCells = crossing ? [new(7, 0), new(7, 2)] : [],
                Places = content.Military.Places.Select(p => p.Id == 1
                    ? p with { Position = new(37, crossing ? 7 : 12) } : p).ToImmutableArray().Add(new(3, new(17, 7), new(1, 1)))
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = enemy.Units.Select(u => u with
                {
                    FormationId = kind == MilitaryOrderKind.Transport ? 500 : 400,
                    Order = kind == MilitaryOrderKind.AttackUnit ? new(kind, null, null) { UnitId = 901 }
                        : kind == MilitaryOrderKind.Move ? new(kind, new(17, 7), null) : new(kind, null, 3)
                }).ToImmutableArray().Add(new(901, 1, new(17, 7), 1000)
                    { FormationId = 400, ServicePlaceId = 1, Order = new(MilitaryOrderKind.Move, new(17, 7), null) }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        });
        var before = h.Engine.Snapshot;
        Assert.Equal(expected, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(before.Units.Single(u => u.Id == 900), h.Engine.Snapshot.Units.Single(u => u.Id == 900));
        if (expected > 0) Assert.Equal(900, h.SingleDeployment().Order.UnitId);
        else Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(1, false, 1)]
    [InlineData(2, false, 0)]
    [InlineData(0, true, 0)]
    [InlineData(3, false, 0)]
    [InlineData(4, false, 0)] // The terrain shortcut crosses the post, the army can skirt it.
    public void ProjectionFollowsBothWaypointLegsAndNeverReplacesAnExistingTemporaryTarget(int route, bool temporary, int expected)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { X = 7, Soldiers = 20000 } : s).ToArray(),
            Military = content.Military! with
            {
                Places = content.Military.Places.Select(p => p.Id == 1 ? p with { Position = new(37, 7) } : p).ToImmutableArray(),
                BlockedCells = route is 0 or 1 or 3 ? [new(7, 0), new(7, 2)] : [],
                TerrainIds = route == 3 ? Enumerable.Range(0, 60).Select(i => i % 20 == 13 ? 1 : 0).ToImmutableArray() : content.Military.TerrainIds,
                Terrains = [new(0, 1, null), new(1, null, null)]
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Units = enemy.Units.Select(u => u with
                {
                    Position = route == 1 ? new(57, 12) : u.Position,
                    Waypoint = route == 1 ? new(57, 7) : route == 2 ? new(57, 12) : new(17, 7),
                    Order = temporary ? new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 901 } :
                        new(MilitaryOrderKind.Move, route == 3 ? new(87, 7) : route == 1 ? new(17, 7) : new(17, 12), null),
                    EngagementTargetId = temporary ? 902 : null
                }).ToImmutableArray()
                    .Add(new(901, 1, new(17, 7), 1000) { FormationId = 400, Order = new(MilitaryOrderKind.Move, new(17, 7), null) })
                    .Add(new(902, 1, new(57, 12), 1000) { FormationId = 400, Order = new(MilitaryOrderKind.Move, new(57, 12), null) }),
                Simulation = enemy.Simulation with { NextUnitId = 903 }
            };
        });
        var before = h.Engine.Snapshot;
        Assert.Equal(expected, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(before.Units.Single(u => u.Id == 900), h.Engine.Snapshot.Units.Single(u => u.Id == 900));
        if (expected > 0) Assert.Equal(900, h.SingleDeployment().Order.UnitId);
    }

    [Theory]
    [InlineData(true, false, 2, false)]
    [InlineData(true, false, 2, true)]
    [InlineData(true, false, 2, true, true)]
    [InlineData(false, false, 2, false)]
    [InlineData(false, false, 3, false)]
    [InlineData(false, true, 2, false)]
    public void AttackRouteChecksConstructionConflictAndPassesUnownedFacilities(bool construction, bool barbarian,
        int initialTarget, bool child, bool contact = false)
    {
        var content = WithConstruction(Fixture());
        content = content with
        {
            UnbuiltPlaces = [],
            Forces = content.Forces.Select(f => f.Id == 1 && barbarian ? f with
                { IsBarbarian = true, FormationGrants = [new(400, FormationGrantCondition.Barbarian)] } : f).ToArray(),
            Settlements = content.Settlements.Append(content.Settlements[1] with
                { Id = 3, OwnerId = null, CorpsId = null, X = 5, Soldiers = 0, Morale = 0,
                    MerchantPresenceChance = 0, Kind = SettlementKind.Facility }).ToArray(),
            Military = content.Military! with
            {
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 701 }).ToImmutableArray()
                    .Add(new(3, new(27, 7), new(1, 1)) { FacilityTypeId = 701, Combat = new(1, 1, 1, 1, 10) }),
                Facilities = content.Military.Facilities.Select(f => f with { IsWork = true }).ToImmutableArray()
                    .Add(content.Military.Facilities[0] with { Id = 701 }),
                ConstructionSites = [new(3, new(37, 7), [700])],
                Formations = content.Military.Formations.Select(f => f.Id == 400 ? f with { IsCommon = !barbarian } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => w with
        {
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = barbarian } : f).ToArray(),
            Corps = child ? [.. w.Corps, new(3, 1, 2, new(100, 100))] : w.Corps,
            Units = [new(900, 1, new(17, 7), 1000)
            {
                FormationId = construction ? 600 : 500, CorpsId = child ? 3 : 1, ServicePlaceId = 1,
                ContactTarget = contact ? new(3, true) : null,
                Order = construction ? new(MilitaryOrderKind.Construct, null, null) { Construction = new(3, 700, new(37, 7), 2) }
                    : new(MilitaryOrderKind.Transport, null, 3),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            }],
            Officers = w.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 900 } : p).ToImmutableArray(),
            Simulation = (barbarian ? PlayerOpponent(w) : w).Simulation with { NextUnitId = 901 }
        });

        var report = h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, initialTarget));
        Assert.Equal(construction ? 0 : 1, report.Submitted);
        if (!construction) Assert.Equal(initialTarget, h.SingleDeployment().Order.SettlementId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttackConvertsItsRouteToConstructionWithStableSiteTies(bool reverse)
    {
        var content = Fixture();
        var sites = new[] { new ConstructionSite(3, new(27, 6), [700]), new ConstructionSite(3, new(27, 8), [700]) };
        if (reverse) Array.Reverse(sites);
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 60000 } : s).ToArray(),
            UnbuiltPlaces = [new(3, new(27, 7))],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with
            {
                Formations = content.Military.Formations.Add(new(600, 10, 0, 30000, 5, new(1, 1), TravelMode.Land)),
                ConstructionFormations = new(600, null),
                Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, [])],
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 700 }).ToImmutableArray(),
                ConstructionSites = sites.ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 4 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray()
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { OrdinaryFacilityIds = [700] } }
        };
        var h = new Harness(content);
        var report = h.Run(AiWork.Attack);
        Assert.Equal(1, report.Submitted);
        var command = Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.RegionId);
        Assert.Equal(700, command.FacilityTypeId);
        Assert.Equal(sites[0].Position, command.Position);
        Assert.Equal(99000u, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(MilitaryOrderKind.Construct, Assert.Single(h.Engine.Snapshot.Units).Order!.Kind);
        var operation = Assert.Single(h.Military.Campaigns);
        Assert.Equal(2, operation.ObjectiveId);
        Assert.Equal(CampaignPhase.Preparing, operation.Phase);
    }
}
