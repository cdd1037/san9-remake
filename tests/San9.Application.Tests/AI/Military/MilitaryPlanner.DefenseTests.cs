using System.Collections.Immutable;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class SupportMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static ScenarioInitialState HarborUnderFire(bool canReply = false, bool slow = false)
    {
        var basis = SupportReliefFixture(6);
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3
                ? s with { Kind = SettlementKind.Facility, Soldiers = 18892 }
                : s.Id == 1 ? s with { Soldiers = 47518 } : s).ToArray(),
            Military = basis.Military! with
            {
                Facilities = basis.Military.Facilities.Add(basis.Military.Facilities[0] with { Id = 701, IsHarbor = true }),
                Places = basis.Military.Places.Select(p => p.Id == 3 ? p with
                    { FacilityTypeId = 701, Attack = new(canReply ? 12 : 5, false) } : p).ToImmutableArray(),
                Formations = basis.Military.Formations.Select(f => f.Id == 400 && slow ? f with { MovementBudget = 1 } : f)
                    .Append(basis.Military.Formations[0] with { Id = 600, MovementBudget = slow ? 1 : 10, Attack = new(12, true) { RangedSiege = true } })
                    .ToImmutableArray()
            }
        };
    }

    private static WorldSnapshot HarborAttack(WorldSnapshot w, string scenario)
    {
        var world = EnemyArmy(w, target: 3);
        var enemy = world.Units.Single() with
        {
            Soldiers = 10000, FormationId = 600, Position = new(scenario == "out-of-range" ? 57 : 37, 7),
            Order = scenario == "passing" ? new(MilitaryOrderKind.Move, new(12, 7), null) : world.Units.Single().Order,
            DepartureDaysRemaining = scenario == "waiting" ? 2 : 0
        };
        return world with { Units = [enemy] };
    }

    [Theory]
    [InlineData("attacking", true, 1)]
    [InlineData("frontier", true, 1)]
    [InlineData("reply", false, 0)]
    [InlineData("out-of-range", false, 0)]
    [InlineData("passing", false, 0)]
    [InlineData("waiting", false, 0)]
    [InlineData("covered", true, 0)]
    [InlineData("late-cover", true, 1)]
    [InlineData("too-far", true, 0)]
    [InlineData("falls-first", true, 0)]
    [InlineData("held-by-return", true, 1)]
    [InlineData("short-source", true, 0)]
    [InlineData("small-relief", true, 1)]
    [InlineData("local", true, 3)]
    public void UnansweredHarborAttackCallsForATimelyFieldInterception(string scenario, bool unanswered, int expectedSource)
    {
        var content = HarborUnderFire(scenario == "reply", scenario == "too-far");
        if (scenario == "frontier")
            content = content with { Military = content.Military! with
                { RegionIds = content.Military.RegionIds.Select((id, i) => i < 10 ? 1 : id).ToImmutableArray() } };
        var h = new Harness(content, w =>
        {
            var world = HarborAttack(w, scenario);
            return scenario switch
            {
                "covered" or "late-cover" => world with
                {
                    Units = [.. world.Units, new(901, 1, new(32, 7), 10000) { FormationId = 400, Morale = 100,
                        DepartureDaysRemaining = scenario == "late-cover" ? 9 : 0,
                        ServicePlaceId = 1, Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 } }],
                    Simulation = world.Simulation with { NextUnitId = 902 }
                },
                "falls-first" or "held-by-return" => world with
                {
                    Settlements = world.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 1 } : s).ToArray(),
                    Units = scenario == "falls-first" ? world.Units : [.. world.Units,
                        new(901, 1, new(27, 7), 18000) { FormationId = 400, Morale = 100, ServicePlaceId = 3,
                            Order = new(MilitaryOrderKind.Return, null, 3) }],
                    Simulation = world.Simulation with { NextUnitId = 902 }
                },
                "local" => world with { Officers = world.Officers.Select(p => p.OwnerId == 1
                    ? p with { SettlementId = 3 } : p).ToArray() },
                "short-source" or "small-relief" => world with { Settlements = world.Settlements.Select(s => s.Id == 1
                    ? s with { Soldiers = scenario == "short-source" ? 14999u : 15000u } : s).ToArray() },
                _ => world
            };
        });
        var before = h.Engine.Snapshot;
        if (scenario == "frontier")
        {
            Assert.True(new StrategicGeography(content, new(content.Military!), before).Frontier(1, 1));
            Assert.Equal(40000u, content.AiPolicy.Military.FrontierCityReserve);
        }
        var query = new MilitaryOrderQuery(before, new(content.Military!));
        Assert.Equal(unanswered, query.IsUnansweredSiege(900, 3));
        Assert.False(query.IsUnansweredSiege(900, 1));
        var report = h.Run(AiWork.Deploy);
        if (expectedSource == 0)
        {
            Assert.Equal(0, report.Submitted);
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var command = h.SingleDeployment();
        Assert.Equal(expectedSource, command.SettlementId);
        Assert.Equal(MilitaryOrderKind.AttackUnit, command.Order.Kind);
        Assert.Equal(900, command.Order.UnitId);
        Assert.Equal(scenario == "small-relief" ? 5000u : 10000u, command.Soldiers);
        Assert.Equal(0, command.DepartureDelayDays);
        Assert.True(h.Engine.Snapshot.Settlements.Single(s => s.Id == expectedSource).Soldiers >= 8000);
    }

    [Theory]
    [InlineData("open", 5227u)]
    [InlineData("also-under-attack", 0u)]
    [InlineData("timely", 0u)]
    [InlineData("partial", 2227u)]
    [InlineData("late", 5227u)]
    [InlineData("unrelated", 5227u)]
    [InlineData("slow", 0u)]
    [InlineData("wounded", 5226u)]
    [InlineData("transport", 0u)]
    public void OnlyASafeNearbyPassLendsItsReserveForTheActualCityDeficit(string scenario, uint expected)
    {
        var basis = SupportReliefFixture(1, facility: true);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 5906 }
                : s.Id == 1 ? s with { Soldiers = 10000 } : s).ToArray(),
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { FortifiedFacilityIds = [700] } },
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations
                    .Add(basis.Military.Formations[0] with { Id = 600, MovementBudget = 1 }),
            }
        };
        if (scenario == "slow") content = content with { AiPolicy = content.AiPolicy with
            { Military = content.AiPolicy.Military with { Formations = content.AiPolicy.Military.Formations
                .SetItem(AiFormationRole.March, 600) } } };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w, target: 3);
            var attack = world.Units.Single() with { Soldiers = 11133 };
            if (scenario is "open" or "slow") return world with { Units = [attack] };
            var other = scenario == "also-under-attack" ? new UnitState(901, 2, new(17, 7), 4000)
            {
                FormationId = 400, Morale = 100, ServicePlaceId = 2, Order = new(MilitaryOrderKind.AttackSettlement, null, 1)
            } : new UnitState(901, 1, new(scenario == "late" ? 82 : 37, 7),
                scenario == "partial" ? 3000u : scenario == "wounded" ? 1u : 6000u)
            {
                FormationId = scenario == "late" ? 600 : scenario == "transport" ? 500 : 400,
                Morale = 100, ServicePlaceId = 3, Wounded = scenario == "wounded" ? 6000u : 0u,
                Order = scenario switch
                {
                    "unrelated" => new(MilitaryOrderKind.AttackSettlement, null, 2),
                    "transport" => new(MilitaryOrderKind.Transport, null, 3),
                    _ => new(MilitaryOrderKind.Return, null, 3)
                }
            };
            return world with { Units = [attack, other], Simulation = world.Simulation with { NextUnitId = 902 } };
        });
        var result = h.Run(AiWork.Deploy);
        Assert.Equal(expected == 0 ? 0 : 1, result.Submitted);
        Assert.Equal(10000 - expected, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        if (expected == 0) return;
        var command = h.SingleDeployment();
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(3, command.Order.SettlementId);
        Assert.Equal(expected, command.Soldiers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIncomingFastEnemyIsCoveredByTheSlowDefenderLeavingFromItsObjective(bool approachingByWater)
    {
        var basis = Fixture();
        if (approachingByWater)
        {
            basis = WithNavalFormations(basis);
            basis = basis with { Military = basis.Military! with
            {
                TerrainIds = basis.Military.TerrainIds.Select((id, i) => i % 20 is >= 5 and <= 12 ? 1 : id).ToImmutableArray(),
                Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }]
            } };
        }
        var land = basis.Military!.Formations[0];
        // The enemy is already approaching. The long trip to its current position does
        // not justify replacing the field formation with a pure marching formation.
        var content = basis with
        {
            Military = basis.Military with { Formations = basis.Military.Formations.Add(land with
                { Id = 600, MovementBudget = 1 }) },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.SetItem(AiFormationRole.Defense, 600) } }
        };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w);
            return approachingByWater
                ? world with { Units = [world.Units.Single() with { NavalFormationId = 800 }] }
                : world;
        });
        Assert.Equal(1, h.Run(AiWork.Deploy).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(900, command.Order.UnitId);
        Assert.Equal(20000u, command.Soldiers);
        if (approachingByWater) Assert.Equal(801, command.NavalFormationId);
        Assert.Equal(600, command.FormationId);
        Assert.Equal(0, h.Run(AiWork.Deploy).Submitted);
    }
}
