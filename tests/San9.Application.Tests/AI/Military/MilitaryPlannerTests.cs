using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OrdinaryAttackFiltersBlockedOriginsBeforePlanning(int state)
    {
        var h = new Harness(Fixture(), w =>
        {
            if (state == 0) return w;
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = enemy.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = state == 1 ? 5 : 0 } : s).ToArray(),
                Units = [.. enemy.Units.Select(u => u with { Position = state == 2 ? new(8, 7) : u.Position })]
            };
        });
        var before = h.Engine.Snapshot;
        Assert.Equal(state == 2, MilitaryEngagementQuery.Capture(before, new(Fixture().Military!)).Settlements.Contains(1));
        var report = h.Run(AiWork.Attack, 1);
        Assert.Equal(state == 0 ? 1 : 0, report.Submitted);
        if (state != 0)
        {
            Assert.Equal(0, report.Attempts);
            Assert.Empty(h.Commands);
            StateAssert.Equal(before, h.Engine.Snapshot);
        }
    }

    [Fact]
    public void AttackUsesAuthoredFormationReferencesAndActuallyRemovesTroopsAndMembers()
    {
        var h = new Harness(Fixture());
        var report = h.Run(AiWork.Attack);
        var command = h.SingleDeployment();
        Assert.Equal(1, report.Submitted);
        Assert.Equal(400, command.FormationId);
        Assert.Equal(10000u, command.Soldiers);
        Assert.Equal(80000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(new UnitPolicies(false, false, true, true), command.Policies);
        Assert.All(command.OfficerIds, id => Assert.NotNull(h.Engine.Snapshot.Officers.Single(p => p.Id == id).UnitId));
    }

    [Theory]
    [InlineData("target-city", 2)]
    [InlineData("neighbor-city", 2)]
    [InlineData("neighbor-facility", 2)]
    [InlineData("across-gap", 2)]
    [InlineData("other-corps", 0)]
    [InlineData("single-officer", 0)]
    public void AttackCollectsSourcesAroundTheFinalTargetWithoutBorrowingUnrelatedOrOtherCorpsTroops(string relation, int expected)
    {
        bool city = relation is "neighbor-city" or "other-corps" or "single-officer";
        bool distant = relation == "across-gap";
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 30000 } : s with { Soldiers = 20000 })
                .Append(content.Settlements[0] with { Id = 3, X = city || distant ? 17 : 11, Soldiers = 20000,
                    Kind = city ? SettlementKind.City : SettlementKind.Facility, CorpsId = relation == "other-corps" ? 3 : null })
                .Append(content.Settlements[0] with { Id = 4, X = 19, Soldiers = 0, Morale = 0 }).ToArray(),
            Officers = content.Officers.Select(p => (p.State.Id == 11 || p.State.Id == 12 && relation != "single-officer") ? p with { State = p.State with
                { SettlementId = 3, Status = relation == "other-corps" && p.State.Id == 11 ? OfficerStatus.Governor : OfficerStatus.Serving } } : p).ToArray(),
            Information = content.Information with { Corps = relation == "other-corps"
                ? content.Information.Corps.Append(new(3, 1, 11, new(1000, 1000))).ToArray() : content.Information.Corps },
            CityConnections = [new(1, 2), new(2, 1), new(2, city ? 3 : 4)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = city ? 3 : relation == "target-city" ? 2 : 4, [4] = 4, [5] = 4 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4", [5] = "region.5" },
            UnbuiltPlaces = distant ? [new(5, new(77, 7))] : [],
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(city || distant ? 87 : 57, 7), new(1, 1)))
                    .Add(new(4, new(97, 7), new(1, 1))),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 19 ? 4 :
                    city || distant ? i % 20 >= 16 ? 3 : distant && i % 20 >= 14 ? 5 : i % 20 < 10 ? 1 : 2
                        : i % 20 is 10 or 11 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(expected, h.Run(AiWork.Attack, 2).Submitted);
        if (expected > 0)
        {
            Assert.Equal(expected == 1 ? new[] { 1 } : new[] { 1, 3 }, h.Commands.Cast<DeployUnitCommand>().Select(c => c.SettlementId).ToArray());
            Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(2, c.Order.SettlementId));
        }
        else Assert.Empty(h.Commands);
    }

    [Fact]
    public void UnreachableRouteDoesNotBecomeAZeroDayAttack()
    {
        var content = Fixture();
        content = content with { Military = content.Military! with
        {
            TerrainIds = Enumerable.Range(0, 60).Select(i => i % 20 == 8 ? 1 : 0).ToImmutableArray(),
            Terrains = [new(0, 1, null), new(1, null, null)]
        } };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(AiWork.Attack).Submitted);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void RefusedAttackConsumesFiniteAllocationsWithoutReservingActualResources()
    {
        var h = new Harness(Fixture(), reject: true);
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.Attack);
        Assert.Equal(1, report.Rejected);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void ResidualWorkCannotPromiseTrainingWhenTheActionIsDisabled()
    {
        var basis = Fixture();
        var content = basis with { Settlements = basis.Settlements.Select(s => s.Id == 1
            ? s with { Morale = 89 } : s).ToArray() };
        var enabled = new Harness(content with { AiPolicy = content.AiPolicy.Without(AiWork.Residual) });
        var disabled = new Harness(content with { AiPolicy = content.AiPolicy.Without(AiWork.Train) });
        Assert.Equal(0, enabled.Run(AiWork.Attack).Submitted);
        Assert.Equal(0, disabled.Run(AiWork.Attack).Submitted);
        Assert.Contains(enabled.Military.Campaigns, c => c.BaseId == 1 && c.Preparing);
        Assert.Empty(disabled.Military.Campaigns);
    }

    [Fact]
    public void ActualAutomaticCampaignCapturesAndSurvivesRestore()
    {
        var content = Fixture();
        // Isolate the military chain from personnel reassignment and unrelated random events.
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 9000 } : s).ToArray(),
            AiPolicy = content.AiPolicy with { WorkRules = content.AiPolicy.WorkRules.ToImmutableDictionary(
                p => p.Key, p => p.Value with { Enabled = p.Key is AiWork.Attack or AiWork.Recruit or
                    AiWork.Train or AiWork.Commerce or AiWork.Cultivation or AiWork.Residual }) }
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        bool captured = false;
        var history = new List<DomainEvent>();
        for (int turn = 0; turn < 12 && !captured; turn++)
        {
            var restored = SaveService.Decode(SaveService.Encode(session), content);
            var events = session.AdvanceXun().Events;
            history.AddRange(events);
            EventAssert.Equal(events, restored.AdvanceXun().Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
            captured = session.Snapshot.Settlements.Single(s => s.Id == 2).OwnerId == 1;
        }
        Assert.True(captured);
        int firstDeployment = history.FindIndex(e => e is UnitDeployedEvent { SettlementId: 1 });
        Assert.True(firstDeployment > 0);
        Assert.Contains(history.Take(firstDeployment), e => e is DevelopmentCompletedEvent { Command.Activity: DomesticActivity.Recruit });
        Assert.Contains(history.Take(firstDeployment), e => e is DevelopmentCompletedEvent { Command.Activity: DomesticActivity.Commerce or DomesticActivity.Cultivation });
    }

    [Theory]
    [InlineData(AiWork.Attack)]
    [InlineData(AiWork.FulfillRequest)]
    [InlineData(AiWork.Deploy)]
    [InlineData(AiWork.Retreat)]
    public void MilitaryDecisionsDoNotDependOnPlayerOrderDisplay(AiWork work)
    {
        var visibleDraws = new List<int>();
        var hiddenDraws = new List<int>();
        Harness Create(bool visible, List<int> draws) => new(Fixture(), w => EnemyArmy(w) with
        {
            Simulation = w.Simulation with { OtherForceOrdersVisible = visible, NextUnitId = 901 }
        }, maximum => { draws.Add(maximum); return 0; });
        var visible = Create(true, visibleDraws);
        var hidden = Create(false, hiddenDraws);
        var expected = visible.Run(work);
        var actual = hidden.Run(work);
        Assert.Equal(expected.End, actual.End);
        Assert.Equal(expected.Attempts, actual.Attempts);
        Assert.Equal(expected.Submitted, actual.Submitted);
        Assert.Equal(expected.PathQueries, actual.PathQueries);
        Assert.Equal(visibleDraws, hiddenDraws);
        string Commands(Harness h) => System.Text.Json.JsonSerializer.Serialize(h.Commands);
        Assert.Equal(Commands(visible), Commands(hidden));
        var world = hidden.Engine.Snapshot;
        StateAssert.Equal(visible.Engine.Snapshot, world with
            { Simulation = world.Simulation with { OtherForceOrdersVisible = true } });
    }

    [Fact]
    public void PublicRouteTraceDistinguishesAlreadyArrivedFromUnreachable()
    {
        var content = Fixture();
        var h = new Harness(content);
        var unit = new UnitState(0, 1, new(27, 7), 1000) { FormationId = 400, Order = new(MilitaryOrderKind.Move, new(27, 7), null) };
        var arrived = MilitaryRouteQuery.Plan(h.Engine.Snapshot, new(content.Military!), unit, null);
        Assert.Equal(NavigationStatus.Arrived, arrived.Status);
        Assert.Equal(unit.Position, Assert.Single(arrived.Steps));
        Assert.Null(arrived.Days);
        content = content with { Military = content.Military! with
            { TerrainIds = Enumerable.Range(0, 60).Select(i => i % 20 == 8 ? 1 : 0).ToImmutableArray(), Terrains = [new(0, 1, null), new(1, null, null)] } };
        var blocked = new Harness(content);
        var unreachable = MilitaryRouteQuery.Plan(blocked.Engine.Snapshot, new(content.Military!), unit with
            { Order = new(MilitaryOrderKind.Move, new(67, 7), null) }, null);
        Assert.Equal(NavigationStatus.Unreachable, unreachable.Status);
        Assert.Null(unreachable.Days);
    }

    [Fact]
    public void UnoccupiedTargetUsesTheOrdinaryDeploymentCommand()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 5, OwnerId = null, Soldiers = 0, Morale = 0,
                Kind = SettlementKind.Facility }).ToArray(),
            Information = content.Information with { Relations = [new(1, 2, 100)] },
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(27, 7), new(1, 1))
                { Combat = new(1, 1, 1, 1, 10) }) }
        };
        var h = new Harness(content);
        var report = h.Run(AiWork.Attack);
        Assert.True(report.Submitted == 1, report.ToString());
        Assert.Equal(3, h.SingleDeployment().Order.SettlementId);
    }
}
