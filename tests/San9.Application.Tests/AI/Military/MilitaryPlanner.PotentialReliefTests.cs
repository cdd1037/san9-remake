using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static Harness ReliefForecast(string scenario)
    {
        var basis = scenario == "siege" ? AssaultFixture(0, 10, 3000) : WaveFixture(9, 3000, personality: 1);
        var map = basis.Military!;
        int cost = scenario == "short" ? 1 : 3;
        int officers = scenario switch { "vacant" => 0, "one" => 1, _ => 4 };
        var content = basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Durability = 500, MaxDurability = 500 },
                basis.Settlements[1] with { Id = 3, X = 17, Soldiers = scenario == "reserve" ? 15000u : 49000u }],
            Officers = [.. basis.Officers, .. Enumerable.Range(101, officers).Select(id => new OfficerInitialState($"person.{id}",
                basis.Officers[^1].State with { Id = id, Status = OfficerStatus.Serving, SettlementId = 3 }))],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "relief" },
            Military = map with
            {
                Places = map.Places.Add(map.Places[1] with { Id = 3, Position = new(87, 7) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 10 ? 1 : i % 20 < 16 ? 2 : 3)).ToImmutableArray(),
                TerrainIds = Enumerable.Range(0, 60).Select(i => scenario is "blocked" or "alternate" && i % 20 == 15 ? 1 : 0).ToImmutableArray(),
                Terrains = [new(0, cost, null), new(1, null, 1) { IsWater = true }]
            }
        };
        if (scenario is "defenderHarbor" or "attackerHarbor")
        {
            var port = WithNavalFormations(content, harbor: true);
            int equipped = scenario == "defenderHarbor" ? 2 : 1;
            content = port with
            {
                RegionCityIds = new(port.RegionCityIds) { [3] = 3 },
                Forces = port.Forces.Select(f => f.Id == equipped ? f with { ProvidedTactics = [7000] } : f).ToArray(),
                AiPolicy = port.AiPolicy with { Military = port.AiPolicy.Military with { HarborReliefTacticId = 7000 } },
                Military = port.Military! with { Tactics = [new(7000, 2, TacticEffect.Martial, 20, 1, 0, true, true, [400])] }
            };
        }
        // The larger reserve is behind impassable water. The smaller one can reach the wall.
        if (scenario == "alternate")
            content = content with
            {
                Settlements = [.. content.Settlements, content.Settlements[2] with { Id = 4, X = 14, Soldiers = 29000 }],
                Officers = [.. content.Officers, .. Enumerable.Range(105, 2).Select(id => new OfficerInitialState($"person.{id}",
                    content.Officers[^1].State with { Id = id, SettlementId = 4 }))],
                RegionCityIds = new(content.RegionCityIds) { [4] = 4 },
                RegionNameKeys = new(content.RegionNameKeys) { [4] = "alternate" },
                Military = content.Military with { Places = content.Military.Places.Add(map.Places[1] with { Id = 4, Position = new(72, 7) }) }
            };
        return new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id switch
            {
                1 when scenario == "limited" => s with { Soldiers = 20000 },
                2 when scenario == "return" => s with { SoldierCapacity = 13000 },
                2 when scenario == "full" => s with { SoldierCapacity = 8000 },
                3 when scenario == "pressure" => s with { Soldiers = 35000 },
                3 when scenario == "confused" => s with { ConfusionDaysRemaining = 10 },
                _ => s
            }).ToArray(),
            Units = scenario switch
            {
                "return" => [new(901, 2, new(72, 7), 10000) { FormationId = 400, ServicePlaceId = 3,
                    HasEnteredDailyCycle = true, Order = new(MilitaryOrderKind.Return, null, 2) }],
                "pressure" => [new(901, 1, new(82, 7), 30000) { FormationId = 400, ServicePlaceId = 1,
                    HasEnteredDailyCycle = true, Order = new(MilitaryOrderKind.AttackSettlement, null, 3) }],
                _ => []
            },
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
    }

    [Fact]
    public void TheOpeningWaveCoversExpectedGarrisonGrowthBeforeAddingAnEscort()
    {
        var h = ReliefForecast("siege");
        Assert.Equal(3, h.Run(AiWork.Attack, 3).Submitted);
        Assert.Equal([700, 700, 650], h.Commands.Cast<DeployUnitCommand>().Select(c => c.FormationId));
    }

    [Theory]
    [InlineData("nearby", 5)]
    [InlineData("defenderHarbor", 5)]
    [InlineData("attackerHarbor", 1)]
    [InlineData("return", 2)] // Known relief fills the remaining space. Do not predict another wave on top.
    [InlineData("one", 1)]
    [InlineData("reserve", 1)]
    [InlineData("pressure", 1)]
    [InlineData("vacant", 1)]
    [InlineData("confused", 1)]
    [InlineData("full", 1)]
    [InlineData("short", 1)]
    [InlineData("blocked", 1)]
    [InlineData("alternate", 3)]
    [InlineData("limited", 0)] // The garrison alone is weak, the timely relief exceeds our available strength.
    public void NearbyReliefChangesOpeningStrengthOnlyWhenItCanMaterialize(string scenario, int expected)
    {
        var h = ReliefForecast(scenario);
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(2, c.Order.SettlementId));
    }
}
