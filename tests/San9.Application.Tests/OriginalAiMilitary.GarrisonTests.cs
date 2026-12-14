using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    private static ScenarioInitialState GarrisonFixture(ScenarioInitialState basis)
    {
        // Like a tower, the formation can fire before it stops moving. RangedSiege is for wall damage.
        return basis with
        {
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with
                    { Id = 600, Attack = new(12, true) }),
                Tactics = [new(7000, 3, TacticEffect.Martial, 10, 1, 0, true, true, [600])]
            },
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with
                { Formations = basis.OriginalAi.Military.Formations.Add(OriginalAiFormationRole.SiegeTower, 600) } }
        };
    }

    [Theory]
    [InlineData(0, false, 18400)]
    [InlineData(3, false, 21600)]
    [InlineData(3, true, 22950)]
    public void ASecondSortieCannotSpendTheGarrisonFacingTwoTowers(int personality, bool equipped, int reserve)
    {
        var h = new Harness(GarrisonFixture(Fixture()), w =>
        {
            var world = EnemyArmy(w);
            var tower = world.Units.Single() with { Position = new(17, 7), FormationId = 600 };
            return world with
            {
                Settlements = world.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 36000 } : s).ToArray(),
                Officers = world.Officers.Select(p => p.Id == 1 ? p with { Personality = personality }
                    : p.Id == 100 && equipped ? p with { EquippedTacticId = 7000 } : p).ToArray(),
                Units = [tower, tower with { Id = 901, Position = new(15, 7), CommanderId = null, MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty }],
                Simulation = world.Simulation with { NextUnitId = 902 }
            };
        });
        h.Run(OriginalAiWork.Deploy);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(MilitaryOrderKind.AttackUnit, command.Order.Kind);
        Assert.Equal(36000 - reserve, (int)command.Soldiers);
    }

    [Theory]
    [InlineData(false, 4800, 1)]
    [InlineData(true, 4800, 0)]
    [InlineData(false, 1000, 0)]
    public void AnInterceptorCannotReplaceTroopsInsideTheCity(bool returning, int garrison, int expected)
    {
        // At 800 losses per day the smaller garrison falls before the reinforcement can enter.
        var content = GarrisonFixture(SupportReliefFixture());
        var military = content.Military!;
        var tower = military.Formations.Single(f => f.Id == 600);
        content = content with { Military = military with { Formations = military.Formations.Replace(tower,
            tower with { Combat = new(10, 2, 1, 10, 10) }) } };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w, target: 3);
            var attack = world.Units.Single() with { Position = new(37, 7), FormationId = 600 };
            var support = new UnitState(901, 1, new(32, 7), 20000)
            {
                FormationId = 400, ServicePlaceId = 3, Morale = 100,
                Order = returning ? new(MilitaryOrderKind.Return, null, 3)
                    : new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 }
            };
            return world with
            {
                Settlements = world.Settlements.Select(s => s.Id == 3 ? s with
                    { Soldiers = (uint)garrison, Durability = 900, MaxDurability = 900 } : s).ToArray(),
                Units = [attack, support], Simulation = world.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(expected, h.Run(OriginalAiWork.Deploy).Submitted);
        if (expected > 0) Assert.Equal(MilitaryOrderKind.Return, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.Kind);
    }

    [Theory]
    [InlineData(3000, true, 1)]
    [InlineData(3000, false, 0)]
    [InlineData(8000, true, 0)]
    public void OnlyAnImminentGarrisonLossRecallsTheNearbyInterceptor(int soldiers, bool reply, int expected)
    {
        var content = GarrisonFixture(Fixture());
        if (reply) content = content with { Military = content.Military! with
            { Places = content.Military.Places.Select(p => p with { Attack = new(12, false) }).ToImmutableArray() } };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w);
            return world with
            {
                Settlements = world.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = (uint)soldiers } : s).ToArray(),
                Officers = world.Officers.Select(p => p.Id == 2 ? p with { SettlementId = null, UnitId = 901 } : p).ToArray(),
                Units = [world.Units.Single() with { Position = new(17, 7), FormationId = 600 },
                    new(901, 1, new(12, 7), 10000) { FormationId = 400, CommanderId = 2, Morale = 100,
                        ServicePlaceId = 1, CorpsId = 1, Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 900 },
                        MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle)) }],
                Simulation = world.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(expected, h.Run(OriginalAiWork.Retreat).Submitted);
        if (expected == 1) Assert.Equal(1, Assert.IsType<OrderUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }
}
