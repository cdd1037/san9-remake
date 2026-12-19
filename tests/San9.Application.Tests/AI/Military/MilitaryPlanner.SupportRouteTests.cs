using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class SupportMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData("clear", 1)]
    [InlineData("fire", 0)]
    [InlineData("field", 0)]
    [InlineData("weak", 1)]
    [InlineData("late", 1)]
    [InlineData("busy", 1)]
    [InlineData("confused", 1)]
    public void ConvoyChecksFriendlyTerrainWithinEnemyReach(string threat, int submitted)
    {
        var basis = SplitTransportFixture();
        var map = basis.Military!;
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 30000 } :
                s.Id == 3 ? s with { X = 7 } : s with { X = 4, Y = 2 }).ToArray(),
            Military = map with
            {
                Places = map.Places.Select(p => p.Id == 3 ? p with { Position = new(37, 7) } :
                    p.Id == 2 ? p with { Position = new(22, 12), Attack = new(threat == "fire" ? 9 : 1, false) } : p)
                    .ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 7 ? 3 : i == 44 ? 2 : 1)).ToImmutableArray(),
                Formations = map.Formations.Select(f => f.Id == 500 ? f with { Combat = new(8, 8, 8, 8, 50) }
                    : f with { Attack = new(9, false) }).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => threat is "clear" or "fire" ? w : w with
        {
            Units = [new(900, 2, new(22, 2), threat == "weak" ? 300u : 20000u) { FormationId = 400, Morale = 90,
                Order = new(MilitaryOrderKind.Move, new(42, 2), null),
                Condition = threat == "confused" ? UnitCondition.Confused : UnitCondition.Normal,
                ConditionDaysRemaining = threat == "confused" ? 4 : 0,
                DepartureDaysRemaining = threat == "late" ? 7 : 0, ActiveEngagement = threat == "busy" }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        var result = h.Run(AiWork.Transport, 1);
        Assert.Equal(0, result.Rejected);
        Assert.Equal(submitted, result.Submitted);
        if (submitted > 0) Assert.Equal(1, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).DestinationId);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(45, false)]
    public void ExposedConstructionSiteIsSkippedBeforeSpendingFunds(int range, bool build)
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with { Military = basis.Military! with
        {
            Places = basis.Military.Places.Select(p => p.Id == 2 ? p with { Attack = new(range, false) } : p).ToImmutableArray()
        } };
        var h = new Harness(content);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, 3, 700, new(27, 7));
        var result = h.Run(AiWork.Attack, 3);
        Assert.Equal(0, result.Rejected);
        Assert.Equal(build, h.Commands.Any(c => c is ConstructFacilityCommand));
        if (build) return;
        // Rejecting the work site does not consume the available assault orders.
        var attacks = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(attacks, c => Assert.Equal(2, c.Order.SettlementId));
        Assert.True(attacks.Sum(c => (long)c.Soldiers) >= 36000);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(6000, 0)]
    public void ReliefSkipsAColumnLostBeforeItCanEnter(int power, int expected)
    {
        var basis = SupportReliefFixture();
        var content = basis with { Military = basis.Military! with
        {
            Places = basis.Military.Places.Select(p => p.Id == 2 ? p with
                { Attack = new(55, false), Combat = new(power, 1, 1, 1, 50) } : p).ToImmutableArray()
        } };
        var h = new Harness(content, w => EnemyArmy(w, target: 3));
        h.Run(AiWork.Deploy, 1);
        Assert.Equal(expected, h.Commands.OfType<DeployUnitCommand>().Count(c => c.Order.SettlementId == 3));
    }
}
