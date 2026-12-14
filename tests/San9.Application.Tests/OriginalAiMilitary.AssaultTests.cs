using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    private static ScenarioInitialState AssaultFixture(int waterEnd, int towerSpeed = 6, uint defenders = 1000)
    {
        var basis = WithNavalFormations(WaveFixture(8, defenders), false);
        var map = basis.Military!;
        var field = map.Formations[0] with { Combat = new(15, 10, 10, 10, 10) };
        return basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7000, 7001] } }).ToArray(),
            Military = map with
            {
                TerrainIds = Enumerable.Range(0, 60).Select(i => i % 20 >= 6 && i % 20 <= waterEnd ? 1 : 0).ToImmutableArray(),
                Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }],
                Formations = map.Formations.SetItem(0, field)
                    .Add(field with { Id = 600, MovementBudget = 20, Combat = new(9, 9, 10, 7, 10) })
                    .Add(field with { Id = 650, Combat = new(13, 10, 10, 12, 10), Tactics = new(50, 100, [2], []) })
                    .Add(field with { Id = 700, MovementBudget = towerSpeed, Combat = new(10, 40, 10, 7, 10) })
                    .Add(field with { Id = 750, MovementBudget = towerSpeed, Combat = new(10, 10, 40, 8, 10) }),
                Tactics = [new(7000, 6, TacticEffect.CounterTrap, 1, 1, 0, true, false, [400, 600, 650, 700, 750, 800, 801]),
                    new(7001, 2, TacticEffect.Martial, 20, 1, 0, true, true, [400, 600, 650, 700, 750, 800, 801])]
            },
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with
                { SlowTerrainIds = [1], Formations = basis.OriginalAi.Military.Formations
                    .SetItem(OriginalAiFormationRole.March, 600).Add(OriginalAiFormationRole.Mobile, 650)
                    .Add(OriginalAiFormationRole.SiegeTower, 700).Add(OriginalAiFormationRole.Ram, 750) } }
        };
    }

    [Theory]
    [InlineData(OriginalAiWork.Attack, 0, 700, 800, 7001)]
    [InlineData(OriginalAiWork.Attack, 6, 700, 801, 7001)]
    [InlineData(OriginalAiWork.Attack, 10, 700, 801, 7001)]
    [InlineData(OriginalAiWork.Attack, 13, 600, 801, 7000)]
    [InlineData(OriginalAiWork.FulfillRequest, 10, 700, 801, 7001)]
    public void OnlyWaterAtContactChangesTheLandRoleAndTactic(OriginalAiWork work,
        int waterEnd, int land, int ship, int tactic)
    {
        var h = new Harness(WithFormationRequest(AssaultFixture(waterEnd), work), w => WithFormationRequest(w, work));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var order = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(land, order.FormationId);
        Assert.Equal(ship, order.NavalFormationId);
        Assert.Equal(tactic, order.Tactics[order.OfficerIds[0]]);
    }

    [Theory]
    [InlineData(100, 750)]
    [InlineData(500, 700)]
    public void AWeakWallWithALargeGarrisonFavorsBreaching(int durability, int formation)
    {
        var h = new Harness(AssaultFixture(6, defenders: 15000), w => w with
            { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = durability, MaxDurability = 500 } : s).ToArray() });
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        Assert.Equal(formation, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).FormationId);
    }

    [Theory]
    [InlineData(6, 650)]
    [InlineData(1, 700)]
    public void AFieldEscortMustBeAbleToArriveWithTheSiegeTeam(int towerSpeed, int escort)
    {
        var h = new Harness(AssaultFixture(6, towerSpeed, 20000), w => w with
            { Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 500, MaxDurability = 500 } : s).ToArray() });
        Assert.Equal(2, h.Run(OriginalAiWork.Attack, 2).Submitted);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([700, escort], orders.Select(c => c.FormationId));
        Assert.All(orders, c => Assert.Equal(801, c.NavalFormationId));
    }

    [Fact]
    public void ExpensiveTowerLeavesNoShipBudgetSoTheFieldTeamStillCrosses()
    {
        var basis = AssaultFixture(6);
        var h = new Harness(basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Select(f => f.Id == 700 ? f with { DeploymentCost = 99999 } : f).ToImmutableArray() } });
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(650, command.FormationId);
        Assert.Equal(801, command.NavalFormationId);
    }

    private static ScenarioInitialState StagingFixture(int speed = 1)
    {
        var basis = AssaultFixture(0, speed, 16000);
        var map = basis.Military!;
        return basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Durability = 500, MaxDurability = 500 },
                basis.Settlements[0] with { Id = 3, X = 10, Kind = SettlementKind.Facility, Soldiers = 0, Morale = 0 }],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "port" },
            Military = map with
            {
                Places = map.Places.Add(map.Places[0] with { Id = 3, Position = new(52, 7), FacilityTypeId = 700 }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 8 ? 1 : i % 20 < 12 ? 3 : 2)).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(57, 29, 15, true)]  // A training turn still leaves 82 morale against 71 on the direct march.
    [InlineData(49, 29, 15, false)] // The same detour now misses the direct attack.
    [InlineData(50, 19, 20, false)] // A late arrival also misses training and loses a whole turn.
    [InlineData(51, 19, 20, true)]  // The direct column also loses two days in that comparison.
    [InlineData(40, 7, 20, true)]   // A full turn saved without training.
    [InlineData(30, 8, 20, false)]  // Waiting for orders consumes the small marching gain.
    public void BothApproachesPayForExposedMarching(int direct, int first, int last, bool expected)
    {
        var port = new Harness(StagingFixture()).Engine.Snapshot.Settlements.Single(s => s.Id == 3);
        Assert.Equal(expected, OriginalAiMilitary.WorthStaging(100, 36850, port, direct, first, last));
    }

    [Fact]
    public void FastApproachStationsTheWholeWaveBeforePlanningANewAssault()
    {
        var h = new Harness(StagingFixture());
        Assert.Equal(2, h.Run(OriginalAiWork.Attack, 2).Submitted);
        var stationed = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(stationed, c =>
        {
            Assert.Equal(600, c.FormationId);
            Assert.Equal(MilitaryOrderKind.Return, c.Order.Kind);
            Assert.Equal(3, c.Order.SettlementId);
            Assert.False(c.ConfirmAttack);
        });
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        var after = h.Engine.AdvanceXun().Snapshot;
        Assert.Equal(stationed.Sum(c => (long)c.Soldiers), after.Settlements.Single(s => s.Id == 3).Soldiers);
        Assert.All(stationed.SelectMany(c => c.OfficerIds), id => Assert.Equal(3, after.Officers.Single(p => p.Id == id).SettlementId));
        h.Commands.Clear();
        Assert.True(h.Run(OriginalAiWork.Attack, 2).Submitted > 0);
        Assert.Contains(h.Commands, c => c is DeployUnitCommand
            { SettlementId: 3, FormationId: 700, Order: { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: 2 } });
    }

    [Theory]
    [InlineData("short")]
    [InlineData("full")]
    [InlineData("pressure")]
    [InlineData("reinforcement")]
    [InlineData("crossCorps")]
    public void ACompromisedStopKeepsTheDirectAttack(string reason)
    {
        var basis = StagingFixture(reason == "short" ? 4 : 1);
        if (reason == "crossCorps")
            basis = basis with
            {
                Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { CorpsId = 3 } : s).ToArray(),
                Officers = basis.Officers.Select(o => o.State.Id == 8 ? o with
                    { State = o.State with { SettlementId = 3, Status = OfficerStatus.Governor } } : o).ToArray(),
                Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 1, 8, new(3000, 3000))] }
            };
        var h = new Harness(basis, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 3 && reason == "full" ? s with { SoldierCapacity = 25000 } : s).ToArray(),
            Units = reason is "pressure" or "reinforcement"
                ? [new(900, reason == "pressure" ? 2 : 1, new(56, 7), 1000)
                    { ServicePlaceId = reason == "pressure" ? 2 : 1, FormationId = 400, NavalFormationId = 800,
                        Order = new(MilitaryOrderKind.AttackSettlement, null, reason == "pressure" ? 3 : 2) }] : [],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.True(h.Run(OriginalAiWork.Attack, 2).Submitted > 0);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(MilitaryOrderKind.AttackSettlement, c.Order.Kind));
    }
}
