using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static ScenarioInitialState WideApproach(int offset, uint guard = 100000)
    {
        var basis = PortApproach(guard, range: 14);
        var map = basis.Military!;
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                2 => s with { X = 27, Y = 19 + offset },
                3 => s with { X = 49, Y = 19 },
                4 => s with { X = 5, Y = 19 },
                _ => s
            }).ToArray(),
            Military = map with
            {
                Width = 60, Height = 40, TerrainIds = Enumerable.Repeat(0, 2400).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 2400)
                    .Select(i => (int?)(i % 60 < 2 ? 1 : i % 60 < 14 ? 4 : i % 60 < 42 ? 2 : 3)).ToImmutableArray(),
                Places = map.Places.Select(p => p.Id switch
                {
                    2 => p with { Position = new(137, 97 + offset * 5) },
                    3 => p with { Position = new(247, 97) },
                    4 => p with { Position = new(27, 97) },
                    _ => p
                }).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AStrongCoveringCityCanBeBypassedUsingALegalWaypoint(int offset)
    {
        var content = WideApproach(offset);
        var h = new Harness(content);
        var report = h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, 3));
        Assert.Equal(0, report.Rejected);
        var attack = h.SingleDeployment();
        Assert.Equal(3, attack.Order.SettlementId);
        var via = Assert.IsType<WorldPosition>(attack.Waypoint);
        Assert.Equal(137, via.X);
        // Range 14 plus two cells of clearance, snapped to the nearest cell center.
        Assert.Equal(25, Math.Abs(via.Y - (97 + offset * 5)));
        var w = h.Engine.Snapshot;
        var unit = Assert.Single(w.Units);
        Assert.Equal(attack.Waypoint, unit.ActiveWaypoint);
        var forecast = new MilitaryArrivalForecast(w, new(content.Military!)).Estimate(unit.Id);
        Assert.Equal(ArrivalEstimateStatus.Known, forecast.Status);
        Assert.True(forecast.Days > 0);
    }

    [Fact]
    public void QuietApproachesDoNotAddWaypoints()
    {
        var h = new Harness(WideApproach(5));
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, 3));
        Assert.Null(h.SingleDeployment().Waypoint);
    }

    private static ScenarioInitialState CoveredPass()
    {
        var basis = WideApproach(1, 16000);
        var map = basis.Military!;
        return basis with
        {
            Settlements = [.. basis.Settlements,
                basis.Settlements[3] with { Id = 5, X = 27, Y = 25, Soldiers = 30000 }],
            Officers = basis.Officers.Select(o => o.State.Id is 10 or 11
                ? o with { State = o.State with { SettlementId = 5 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [5] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "flank" },
            Military = map with
            {
                Places = [.. map.Places, map.Places[3] with { Id = 5, Position = new(137, 127) }],
                // The post at (27, 25) closes one flank. Block the other until the detour opens.
                BlockedCells = [new(27, 15)],
                RegionIds = map.RegionIds.Select((p, i) => i / 60 >= 24 && i % 60 is >= 22 and <= 32 ?
                    5 : p).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoveringAttackMustBeAcceptedBeforeTheMainColumnLeaves(bool reject)
    {
        var h = new Harness(CoveredPass(), rejectCommand: c => reject && c is DeployUnitCommand { SettlementId: 5 });
        var report = h.Military.Run(AiWork.Attack, 2, h.State, new(1, AiMode.TargetSettlement, null, 3));
        Assert.Equal(reject ? 1 : 0, report.Rejected);
        var first = Assert.IsType<DeployUnitCommand>(h.Commands[0]);
        Assert.Equal(5, first.SettlementId);
        Assert.Equal(2, first.Order.SettlementId);
        if (reject)
        {
            // A failed screen leaves room for a direct assault on the covering
            // city. No unit may continue to the exposed objective behind it.
            var alternative = Assert.Single(h.Engine.Snapshot.Units);
            Assert.Equal(2, alternative.Order?.SettlementId);
            Assert.Equal(2, Assert.Single(h.Military.Campaigns).TargetId);
            return;
        }
        var main = Assert.IsType<DeployUnitCommand>(h.Commands[1]);
        Assert.Equal(4, main.SettlementId);
        Assert.Equal(3, main.Order.SettlementId);
        Assert.Equal(2, report.Submitted);
        var operation = Assert.Single(h.Military.Campaigns);
        Assert.Equal(4, operation.BaseId);
        Assert.Equal(3, operation.TargetId);
    }

    [Theory]
    [InlineData(true, false, false, 32000, null)]  // An escort reaches the city in time.
    [InlineData(false, false, false, 32000, MilitaryOrderKind.Return)]
    [InlineData(false, true, false, 32000, MilitaryOrderKind.AttackSettlement)]
    [InlineData(false, false, true, 32000, null)]
    [InlineData(false, false, false, 6948, null)]  // No need to recall an independently viable raid.
    public void LosingCoverRechecksOnlyUnengagedColumnsAtTheNextOrderWindow(
        bool covering, bool detour, bool commanded, int guard, MilitaryOrderKind? expected)
    {
        var content = CoveredPass();
        var first = new Harness(content);
        var strategy = new AiCorpsState(1, AiMode.TargetSettlement, null, 3);
        Assert.Equal(2, first.Military.Run(AiWork.Attack, 2, first.State, strategy).Submitted);
        var world = first.Engine.Snapshot;
        var main = world.Units.Single(u => u.Order?.SettlementId == 3);
        if (detour) content = content with { Military = content.Military! with { BlockedCells = [] } };
        var next = new Harness(content, _ => world with
        {
            Settlements = world.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = (uint)guard } : s).ToArray(),
            Units = world.Units.Select(u => u == main
                ? u with { Position = new(57, 97), Soldiers = 9000, HasEnteredDailyCycle = true, CommandedThisXun = commanded }
                : u with { HasEnteredDailyCycle = true, CommandedThisXun = covering,
                    Order = covering ? u.Order : new(MilitaryOrderKind.Return, null, 5) }).ToArray()
        });
        var previous = first.State with { Campaigns = first.Military.Campaigns };
        var report = next.Military.Run(AiWork.Retreat, 1, previous, strategy);
        Assert.Equal(0, report.Rejected);
        if (expected is null)
        {
            Assert.Empty(next.Commands);
            Assert.Equal(3, Assert.Single(next.Military.Campaigns).TargetId);
            return;
        }
        var change = Assert.IsType<OrderUnitCommand>(Assert.Single(next.Commands));
        Assert.Equal(main.Id, change.UnitId);
        Assert.Equal(expected, change.Order.Kind);
        if (detour)
        {
            Assert.NotNull(change.Waypoint);
            Assert.Equal(main.Order, change.Order);
            Assert.Equal(3, Assert.Single(next.Military.Campaigns).TargetId);
        }
        else Assert.Empty(next.Military.Campaigns);
    }

    [Theory]
    [InlineData(6000, MilitaryOrderKind.AttackSettlement)]
    [InlineData(60000, MilitaryOrderKind.Return)]
    public void ANewBlockerOnTheOnlyRoadChangesTheStepOrForcesAReturn(int strength, MilitaryOrderKind expected)
    {
        var open = PortApproach(6948, range: 1);
        var first = new Harness(open);
        var strategy = new AiCorpsState(1, AiMode.TargetSettlement, null, 3);
        Assert.Equal(1, first.Military.Run(AiWork.Attack, 1, first.State, strategy).Submitted);
        var world = first.Engine.Snapshot;
        var unit = Assert.Single(world.Units);
        Assert.Equal(3, unit.Order!.SettlementId);

        // A newly hostile post occupies the only passage. The objective behind it has not changed hands.
        var map = open.Military!;
        var closed = open with
        {
            Settlements = [.. open.Settlements, open.Settlements[2] with { Id = 5, X = 8, Soldiers = (uint)strength }],
            RegionCityIds = new(open.RegionCityIds) { [5] = 2 },
            RegionNameKeys = new(open.RegionNameKeys) { [5] = "road" },
            Military = map with
            {
                Places = [.. map.Places, map.Places[2] with { Id = 5, Position = new(42, 7) }],
                RegionIds = map.RegionIds.Select((r, i) => i % 20 == 8 ? 5 : r).ToImmutableArray(),
                BlockedCells = [new(8, 0), new(8, 2)]
            }
        };
        var next = new Harness(closed, w => world with
        {
            Settlements = [.. world.Settlements, w.Settlements.Single(p => p.Id == 5)],
            Units = [unit with { Position = new(22, 7), HasEnteredDailyCycle = true, CommandedThisXun = false }]
        });
        var state = next.State.WithCampaigns(1, first.Military.Campaigns);
        var review = next.Military.Run(AiWork.Retreat, 1, state, strategy);
        Assert.Equal(0, review.Rejected);
        var redirect = Assert.IsType<OrderUnitCommand>(Assert.Single(next.Commands));
        Assert.Equal(expected, redirect.Order.Kind);
        if (expected == MilitaryOrderKind.Return) Assert.Empty(next.Military.Campaigns);
        else
        {
            var campaign = Assert.Single(next.Military.Campaigns);
            Assert.Equal(5, redirect.Order.SettlementId);
            Assert.Equal(5, campaign.TargetId);
            Assert.Equal(3, campaign.ObjectiveId);
        }
    }

    [Theory]
    [InlineData(1, 7, 3)]
    [InlineData(2, 7, 2)]
    [InlineData(2, 100, 3)]
    public void OnlyAStaffedFortWithTimeToSallyChangesTheFirstObjective(int staff, int speed, int expected)
    {
        var basis = WideApproach(5, 20000);
        var other = basis.Officers.Single(o => o.State.Id == 100);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 20000 } : s).ToArray(),
            Officers = staff == 1 ? basis.Officers : [.. basis.Officers, other with
                { State = other.State with { Id = 101, Status = OfficerStatus.Serving } }],
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f with { MovementBudget = speed }).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, 3));
        Assert.Equal(expected, h.SingleDeployment().Order.SettlementId);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void SimultaneousThreatsFromOppositeSidesCanStopAnIsolatedAttack(bool opposite, int submitted)
    {
        var basis = PortApproach(100000, range: 1);
        var content = basis with { Military = basis.Military! with
        {
            Formations = basis.Military.Formations.Select(f => f.Id == 400 ? f with { Attack = new(8, true) } : f).ToImmutableArray()
        } };
        UnitState Enemy(int id, int y) => new(id, 2, new(36, y), 30000)
        {
            FormationId = 400, Morale = 90, Order = new(MilitaryOrderKind.Move, new(49, 7), null)
        };
        var h = new Harness(content, w => w with
        {
            Units = [Enemy(900, 2), Enemy(901, opposite ? 12 : 1)],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        Assert.Equal(submitted, h.Military.Run(AiWork.Attack, 1, h.State,
            new(1, AiMode.TargetSettlement, null, 3)).Submitted);
    }

    [Theory]
    [InlineData(90000u, true, 1)]
    [InlineData(15000u, true, 1)]
    [InlineData(14999u, true, 0)]
    [InlineData(90000u, false, 0)]
    public void GarrisonInterceptsOnlyAnExposedColumnWithTimeAndSpareTroops(uint soldiers, bool departed, int submitted)
    {
        var basis = SupportReliefFixture(6);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = soldiers },
                3 => s with { Soldiers = 50000, X = 10 },
                _ => s
            }).ToArray(),
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Select(p => p.Id == 3 ? p with { Position = new(52, 7) } : p).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 6 ? 1 : i % 20 < 12 ? 3 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var world = EnemyArmy(w, target: 3);
            return world with { Units = [world.Units[0] with
                { Position = new(17, 7), HasEnteredDailyCycle = departed, Soldiers = 10000 }] };
        });
        var report = h.Run(AiWork.Deploy, 2);
        Assert.Equal(0, report.Rejected);
        Assert.Equal(submitted, report.Submitted);
        if (submitted == 0) return;
        var command = h.SingleDeployment();
        Assert.Equal(1, command.SettlementId);
        Assert.Equal(900, command.Order.UnitId);
        Assert.Equal(MilitaryOrderKind.AttackUnit, command.Order.Kind);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(12, 0)]
    public void FulfillingAPromiseDoesNotSendAnIsolatedArmyPastAHostileCity(int range, int expected)
    {
        var basis = PortApproach(100000, range);
        var content = basis with
        {
            Forces = [.. basis.Forces, new(3, "requester", 3, 50) { LeaderId = 101 }],
            Settlements = [.. basis.Settlements, basis.Settlements[1] with
                { Id = 5, OwnerId = 3, CorpsId = 3, X = 17, Y = 1 }],
            Officers = [.. basis.Officers, new("requester", new(101, 3, 5, new(30, 30, 30, 30), false)
                { Status = OfficerStatus.Ruler })],
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "requester" },
            Information = basis.Information with { Corps = [.. basis.Information.Corps,
                new(3, 3, 101, new(1000, 1000)) { IsRoot = true }] },
            Military = basis.Military! with { Places = basis.Military.Places.Add(new(5, new(87, 7), new(1, 1))) }
        };
        var h = new Harness(content, w => w with { Simulation = w.Simulation with
            { AttackRequests = [new(1, 3, TargetSettlementId: 3, TargetForceId: 2, RemainingXun: 19)] } });
        Assert.Equal(expected, h.Run(AiWork.FulfillRequest, 1).Submitted);
        Assert.All(h.Commands, c => Assert.Equal(3, Assert.IsType<DeployUnitCommand>(c).Order.SettlementId));
    }

    [Fact]
    public void OnlyTheAcceptedCoveringAttackCountsWhenTheMainOrderIsRejected()
    {
        var h = new Harness(CoveredPass(), rejectCommand: c => c is DeployUnitCommand { SettlementId: 4 });
        var report = h.Military.Run(AiWork.Attack, 2, h.State, new(1, AiMode.TargetSettlement, null, 3));
        Assert.Equal(1, report.Submitted);
        Assert.Equal(1, report.Rejected);
        var unit = Assert.Single(h.Engine.Snapshot.Units);
        Assert.Equal(2, unit.Order?.SettlementId);
        var plan = Assert.Single(h.Military.Campaigns);
        Assert.Equal(5, plan.BaseId);
        Assert.Equal(2, plan.TargetId);
        Assert.Equal(3, plan.ObjectiveId);
        Assert.Equal(CampaignPhase.Advancing, plan.Phase);
    }

    [Fact]
    public void APostThatCannotReachThePassCanLeadTheAttackOnItsCoveringCity()
    {
        var basis = CoveredPass();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                2 => s with { Soldiers = 6948 },
                4 => s with { Soldiers = 12000 },
                _ => s
            }).ToArray(),
            // The flank is a valley whose only exit crosses the covering city.
            Military = basis.Military! with
            {
                // Close the south end of the post's lane so it can only advance toward the city.
                BlockedCells = [.. basis.Military.BlockedCells, new(27, 28),
                    .. Enumerable.Range(20, 8).SelectMany(y => new[] { new MapCell(26, y), new MapCell(28, y) })]
            }
        };
        var h = new Harness(content);
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, AiMode.TargetSettlement, null, 3));
        var order = h.SingleDeployment();
        Assert.Equal(5, order.SettlementId);
        Assert.Equal(2, order.Order.SettlementId);
        var operation = Assert.Single(h.Military.Campaigns);
        Assert.Equal(3, operation.ObjectiveId);
        Assert.Equal(2, operation.TargetId);
        Assert.Equal(5, operation.BaseId);
    }
}
