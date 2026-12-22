using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Application.Diagnostics;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void FulfillmentDistinguishesCityReinforcementFromAnAlreadyAssignedBuilding(bool city, bool friendly, bool blocked)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with
                { Kind = city ? SettlementKind.City : SettlementKind.Facility, MerchantPresenceChance = 0 } : s)
                .Append(content.Settlements[1] with { Id = 3, OwnerId = 3, CorpsId = 3, X = 17 }).ToArray(),
            Officers = content.Officers.Append(new("requester", new(101, 3, 3, new(30, 30, 30, 30), false)
                { Status = OfficerStatus.Ruler })).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [2] = city ? 2 : 1, [3] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            CityConnections = city ? content.CityConnections : [],
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(87, 7), new(1, 1))) },
            Information = content.Information with { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() }
        };
        var h = new Harness(content, w => w with
        {
            Units = [new(900, friendly ? 1 : 3, new(27, 7), 10000) { FormationId = 400, ServicePlaceId = 1,
                HasEnteredDailyCycle = false, Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }],
            Simulation = w.Simulation with { NextUnitId = 901, AttackRequests = [new(1, 3, 2, 2, 19)] }
        });

        Assert.Equal(blocked ? 0 : 1, h.Run(AiWork.FulfillRequest, 1).Submitted);
        if (blocked) Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 5)]
    public void FulfillmentFiltersHostileBuildingsBeforeAllocatingSources(bool blocked, bool alternative, int sourceId)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = [.. content.Settlements,
                content.Settlements[1] with { Id = 3, OwnerId = 3, CorpsId = 3, X = 17 },
                content.Settlements[1] with { Id = 4, X = 7, OwnerId = blocked ? 2 : 1, Soldiers = 0, Morale = 0 }],
            Officers = content.Officers.Append(new("requester", new(101, 3, 3, new(30, 30, 30, 30), false)
                { Status = OfficerStatus.Ruler })).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [3] = 3, [4] = 2 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "requester", [4] = "blocker" },
            Information = content.Information with
                { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() },
            Military = content.Military! with
            {
                Terrains = [new(0, 1, null), new(1, null, null)],
                TerrainIds = Enumerable.Range(0, 60).Select(i => i / 20 == 1 ? 0 : 1).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 6 ? 1 : i % 20 < 9 ? 4 : i % 20 < 16 ? 2 : 3)).ToImmutableArray(),
                Places = content.Military.Places.Add(new(3, new(87, 7), new(1, 1))).Add(new(4, new(37, 7), new(1, 1)))
            }
        };
        if (alternative)
            content = content with
            {
                Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 5, X = 11, Soldiers = 50000 }],
                Officers = content.Officers.Select(p => p.State.Id is >= 7 and <= 12
                    ? p with { State = p.State with { SettlementId = 5 } } : p).ToArray(),
                RegionCityIds = new(content.RegionCityIds) { [5] = 1 },
                RegionNameKeys = new(content.RegionNameKeys) { [5] = "alternative" },
                Military = content.Military with { Places = content.Military.Places.Add(new(5, new(57, 7), new(1, 1))) }
            };
        var trace = new AttackDiagnostics(1);
        var h = new Harness(content, w => w with
            { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } }, diagnostics: trace);
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.FulfillRequest, 1);
        Assert.Equal(sourceId == 0 ? 0 : 1, report.Submitted);
        Assert.Equal(report.Submitted, trace.Submissions.Count);
        Assert.NotEmpty(trace.Candidates);
        Assert.All(trace.Candidates, c => Assert.Equal(3, c.Request?.RequesterForceId));
        if (sourceId == 0)
        {
            Assert.Equal(0, report.Attempts);
            Assert.Empty(h.Commands);
            StateAssert.Equal(before, h.Engine.Snapshot);
        }
        else
        {
            var command = h.SingleDeployment();
            Assert.Equal(sourceId, command.SettlementId);
            var sent = Assert.Single(trace.Submissions);
            Assert.Equal(AiWork.FulfillRequest, sent.Work);
            Assert.True(sent.Accepted);
            Assert.Equal(command, sent.Command);
            var selected = Assert.Single(trace.Candidates, c => c.Assessment == AttackAssessment.Accepted);
            Assert.Equal(sourceId, selected.HomeId);
            Assert.NotNull(selected.Forecast);
            Assert.Equal(0, selected.Assigned);
            Assert.Equal(2, command.Order.SettlementId);
        }
    }

    [Fact]
    public void RepeatedSourceAllocationsReadActualPeopleAndFundsAfterEachSubmission()
    {
        // Isolate the exact 200% allocation boundary from the commander's situational adjustment.
        var basis = WaveFixture(20, 15000, personality: 1);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Durability = 200, MaxDurability = 200 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.Id == 1
                ? p with { State = p.State with { BaseAbilities = new(90, 0, 70, 0) } } : p).ToArray()
        };
        var h = new Harness(content);
        h.Run(AiWork.Attack);
        var commands = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([20000u, 10000u], commands.Select(c => c.Soldiers)); // Exact demand needs no extra team.
        Assert.All(commands, c => Assert.Equal(1, c.SettlementId));
        Assert.Equal(commands.SelectMany(c => c.OfficerIds).Count(), commands.SelectMany(c => c.OfficerIds).Distinct().Count());
        Assert.Equal(60000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(true, 9999, false)]
    [InlineData(true, 10000, true)]
    [InlineData(true, 10001, true)]
    [InlineData(false, 4999, false)]
    [InlineData(false, 5000, true)]
    [InlineData(false, 5001, true)]
    public void FinalCapacityCannotBypassTheSourceMinimum(bool city, uint capacity, bool expected)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 && !city ? s with { Kind = SettlementKind.Facility } : s).ToArray(),
            RegionCityIds = city ? content.RegionCityIds : new() { [1] = 2, [2] = 2 },
            CityConnections = city ? content.CityConnections : [],
            Military = content.Military! with { Formations = content.Military.Formations.Select(f =>
                f.Id == 400 ? f with { SoldierCapacity = capacity } : f).ToImmutableArray() }
        };
        var h = new Harness(content);
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, 1000)]
    [InlineData(false, 1000)]
    [InlineData(false, 15000, false)]
    [InlineData(true, 15000, false)]
    [InlineData(true, 1000, false)]
    [InlineData(false, 1000, false)]
    public void FulfillmentContinuesWithSecondDistinctSourceAndPreservesBothMinimums(bool refuseFirst, uint targetSoldiers = 15000, bool visible = true)
    {
        var content = Fixture(20);
        content = content with
        {
            Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = targetSoldiers } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 3 }).Append(content.Settlements[1] with { Id = 4, X = 17, OwnerId = 3 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id is >= 11 and <= 20 ? p with { State = p.State with { SettlementId = 3 } } : p)
                .Append(new("requester", new(101, 3, 4, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() },
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1, [4] = 4 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1)))
                .Add(new(4, new(87, 7), new(1, 1))) }
        };
        var h = new Harness(content, w => w with { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)], OtherForceOrdersVisible = visible } },
            rejectCommand: c => refuseFirst && c is DeployUnitCommand { SettlementId: 1 });
        Assert.Equal(refuseFirst || targetSoldiers == 1000 ? 1 : 2, h.Run(AiWork.FulfillRequest).Submitted);
        if (targetSoldiers == 1000) Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(10000u, c.Soldiers));
        Assert.Equal(!refuseFirst && targetSoldiers == 1000 ? new[] { 1 } : new[] { 1, 3 },
            h.Commands.Cast<DeployUnitCommand>().Select(c => c.SettlementId));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void ReliefCanDefendAnotherCorpsWithoutBorrowingItsSourceTroops(int ruler)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 15000 } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 7, CorpsId = 3, Soldiers = 1000 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id == 2 ? p with { State = p.State with
                { SettlementId = 3, Status = OfficerStatus.Governor } } : p.State.OwnerId == 1 ? p with
                { State = p.State with { Status = p.State.Id == ruler ? OfficerStatus.Ruler : OfficerStatus.Serving } } : p).ToArray(),
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { LeaderId = ruler } : f).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { LeaderId = ruler } : c)
                .Append(new(3, 1, 2, new(1000, 1000))).ToArray() },
            CityConnections = content.CityConnections.Add(new(1, 3)).Add(new(3, 1)),
            RegionCityIds = new(content.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(37, 7), new(1, 1))),
                RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 is >= 5 and <= 9 ? (int?)3 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => EnemyArmy(w, target: 3));
        var report = h.Run(AiWork.Deploy, 1);
        Assert.True(report.Submitted == 1, report.ToString());
        var command = h.SingleDeployment();
        Assert.Equal(1, command.SettlementId);
        Assert.Equal(3, command.Order.SettlementId);
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(5000u, command.Soldiers);
        Assert.Equal(new[] { ruler }, command.OfficerIds);
        Assert.DoesNotContain(2, command.OfficerIds);
        Assert.Equal(1000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SinglePersonPressureReliefUsesNormalTargetAndItsOwnPoliciesWithoutRandom(bool confused)
    {
        var content = Fixture(1);
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 5, Soldiers = 1000 }).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(27, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, target: 3);
            return enemy with { Settlements = enemy.Settlements.Select(s => s.Id == 3
                ? s with { ConfusionDaysRemaining = confused ? 5 : 0 } : s).ToArray() };
        }, _ => throw new InvalidOperationException("Unexpected planning draw"));
        Assert.Equal(confused ? 0 : 1, h.Run(AiWork.Deploy, 1).Submitted);
        if (confused) { Assert.Empty(h.Commands); return; }
        var command = h.SingleDeployment();
        Assert.Single(command.OfficerIds);
        Assert.Equal(10000u, command.Soldiers);
        Assert.Equal(new UnitPolicies(false, false, false, true), command.Policies);
        Assert.Equal(0, command.DepartureDelayDays);
        Assert.Equal(3, command.Order.SettlementId);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public void ReliefDeductsServiceTroopsAndReturningTroopsBeforeDeploying(bool service, bool returning, int deployed)
    {
        var content = Fixture(1);
        content = content with
        {
            AiPolicy = content.AiPolicy with { Advanced = false },
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 5, Soldiers = 1000 }).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(27, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, target: 3);
            return enemy with
            {
                Units = enemy.Units.ToImmutableArray().Add(new(901, 1, new(37, 7), 19000)
                {
                    FormationId = 400, CorpsId = 1, ServicePlaceId = service ? 3 : 1, CommandedThisXun = returning,
                    Order = returning ? new(MilitaryOrderKind.Return, null, 3) : new(MilitaryOrderKind.Move, new(47, 7), null)
                }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        }, _ => throw new InvalidOperationException("Relief must not draw planning random"));

        Assert.Equal(deployed, h.Run(AiWork.Deploy, 1).Submitted);
        if (deployed == 0) Assert.Empty(h.Commands);
        else Assert.Equal(3, h.SingleDeployment().Order.SettlementId);
    }
}
