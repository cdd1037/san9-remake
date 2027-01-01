using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Application.Tests.LegacyScripts;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed partial class MilitarySessionTests
{
    [Fact]
    public void SavePreservesCandidateOrderAndConsumesOnlyTheFreshPursuitResponse()
    {
        var definition = Fixture() with
        {
            Units = [new(40, 1, new(17, 7), 400)
            {
                FormationId = 7, Morale = 70, ServicePlaceId = 1,
                Order = new(MilitaryOrderKind.Return, null, 2), AutonomousReturn = true, PursuitResponsePending = true
            }, new(2, 1, new(27, 7), 400)
            {
                FormationId = 7, Morale = 70, ServicePlaceId = 1,
                Order = new(MilitaryOrderKind.Return, null, 2), AutonomousReturn = true
            }]
        };
        var session = GameSession.Start(definition, 42);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.Equal([40, 2], restored.Snapshot.Units.Select(u => u.Id));
        Assert.True(restored.Snapshot.Units[0].PursuitResponsePending);
        Assert.False(restored.Snapshot.Units[1].PursuitResponsePending);
        EventAssert.Equal(session.Apply(session.Request(new PrepareAdvanceOperation())).Events,
            restored.Apply(restored.Request(new PrepareAdvanceOperation())).Events);
        EventAssert.Equal(session.Apply(session.Request(new AdvanceDayOperation())).Events,
            restored.Apply(restored.Request(new AdvanceDayOperation())).Events);
        StateAssert.Equal(session.Snapshot, restored.Snapshot);
        var returning = restored.Snapshot.Units.Single(u => u.Id == 40);
        Assert.True(returning.AutonomousReturn);
        Assert.False(returning.PursuitResponsePending);
    }

    [Fact]
    public void UnresolvedReturnSurvivesSaveAndWaitsUntilAServicePlaceReopens()
    {
        var definition = Fixture();
        var session = GameSession.Start(definition, 42);
        Assert.True(session.Execute(new("player"), new TransportUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 2, 0, 100)).Submission.Accepted);
        var captured = session.Capture();
        var unit = Assert.Single(captured.World.Units);
        var pending = new MilitaryOrder(MilitaryOrderKind.Return, null, null);
        Assert.Equal(CommandRejection.InvalidTask, session.Execute(new("player"),
            new OrderUnitCommand(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence, unit.Id, pending)).Submission.Rejection);
        captured = captured with { World = captured.World with
        {
            Units = [unit with { Order = pending, AutonomousReturn = true, ServicePlaceId = null, Position = new(17, 7) }],
            Settlements = captured.World.Settlements.Select(s => s with { Durability = 0 }).ToImmutableArray()
        } };
        session = SaveService.Decode(SaveService.EncodeSnapshot(captured), definition);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.True(Assert.Single(restored.Snapshot.Units).AutonomousReturn);
        EventAssert.Equal(session.AdvanceXun().Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.Equal(pending, Assert.Single(session.Snapshot.Units).Order);
        var waiting = session.Capture();
        var reopened = waiting with { World = waiting.World with
        {
            Settlements = waiting.World.Settlements.Select(s => s.Id == 1 ? s with { Durability = 100 } : s).ToImmutableArray()
        } };
        session = SaveService.Decode(SaveService.EncodeSnapshot(reopened), definition);
        restored = SaveService.Decode(SaveService.Encode(session), definition);
        List<DomainEvent> events = [];
        for (int i = 0; i < 4 && session.Snapshot.Units.Count != 0; i++)
        {
            var result = session.AdvanceXun();
            EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
            events.AddRange(result.Events);
        }
        Assert.Empty(session.Snapshot.Units);
        Assert.Single(events.OfType<UnitAbsorbedEvent>(), e => e.UnitId == unit.Id && e.SettlementId == 1);
        Assert.Contains(events.OfType<ResourceChangedEvent>(), e => e.Reason == "transport-unload" &&
            e.Account.Kind == ResourceOwnerKind.Corps && e.Resource == ResourceKind.Food && e.Actual == 100);
    }

    [Fact]
    public void ActualFacingSurvivesStrategicReassignmentAndBothSaveRestorationModes()
    {
        var definition = Fixture();
        var session = GameSession.Start(definition, 42);
        Assert.True(session.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 7,
            new(MilitaryOrderKind.Move, new(32, 7), null))).Submission.Accepted);
        session.AdvanceXun();
        var unit = Assert.Single(session.Snapshot.Units);
        Assert.Equal(WorldDirection.East, unit.Facing);
        Assert.True(session.Execute(new("player"), new OrderUnitCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, unit.Id, new(MilitaryOrderKind.Move, new(2, 12), null))).Submission.Accepted);
        Assert.Equal(unit.Facing, Assert.Single(session.Snapshot.Units).Facing);
        byte[] bytes = SaveService.Encode(session);
        Assert.Equal(unit.Facing, Assert.Single(SaveService.Decode(bytes, definition).Snapshot.Units).Facing);
        Assert.Equal(unit.Facing, Assert.Single(SaveService.Load(bytes, definition).Snapshot.Units).Facing);
        var invalid = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
        var savedUnit = invalid["session"]!["world"]!["units"]![0]!.AsObject();
        savedUnit["facing"] = 8;
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() => SaveService.Decode(
            System.Text.Encoding.UTF8.GetBytes(invalid.ToJsonString()), definition)).Failure);
        savedUnit.Remove("facing");
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() => SaveService.Decode(
            System.Text.Encoding.UTF8.GetBytes(invalid.ToJsonString()), definition)).Failure);
    }

    [Fact]
    public void SoldierGrowthAtMapEdgeSurvivesTheSaveCodecWithoutMovingTheCenter()
    {
        var basis = Fixture();
        var definition = basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 20000 }, basis.Settlements[1]],
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with { OfficeId = 5 } }],
            Information = basis.Information with { Offices = [new(5, "office", 15000, 0)] },
            Military = basis.Military! with
            {
                Formations = [basis.Military.Formations[0] with
                {
                    SoldierCapacity = 50000, Footprint = new(4, 4),
                    SoldierFootprints = [new(6000, new(5, 5)), new(12000, new(6, 6))]
                }, basis.Military.Formations[1]]
            }
        };
        var session = GameSession.Start(definition, 42);
        Assert.True(session.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 11999, 7,
            new(MilitaryOrderKind.Move, new(0, 7), null)) { Waypoint = new(0, 0) }).Submission.Accepted);
        var before = Assert.Single(session.Snapshot.Units);
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        // The same mutation used when a battle effect adds troops; serialize before restoring an engine.
        new BattleSource(before.Id, false).AddSoldiers(world, 1);
        var saved = session.Capture() with { World = world.CapturePresentation() };
        var restored = SaveService.Decode(SaveService.EncodeSnapshot(saved), definition);
        var after = Assert.Single(restored.Snapshot.Units);
        Assert.Equal(12000u, after.Soldiers);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(before.Waypoint, after.Waypoint);
        Assert.True(new MapOccupancy(after.Position, new MilitaryRulebook(definition.Military).UnitFootprint(after)).Left < 0);
        StateAssert.Equal(saved, restored.Capture());
    }

    [Fact]
    public void UnitOrderPoliciesAndWaypointSurviveSaveLog()
    {
        var definition = Fixture(); var session = GameSession.Start(definition, 42);
        var inputs = new CommandLogFixture(session);
        Assert.True(inputs.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 7,
            new(MilitaryOrderKind.Move, new(32, 7), null)) { DepartureDelayDays = 9 }).Submission.Accepted);
        int unitId = Assert.Single(session.Snapshot.Units).Id;
        var command = new OrderUnitCommand(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence, unitId,
            new(MilitaryOrderKind.Return, null, 2)) { Policies = new(true, true, false, true), Waypoint = new(12, 2) };
        Assert.True(inputs.Execute(new("player"), command).Submission.Accepted);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var unit = Assert.Single(restored.Snapshot.Units);
        Assert.Equal(command.Policies, unit.Policies); Assert.Equal(command.Waypoint, unit.Waypoint);
        Assert.Equal(0, unit.DepartureDaysRemaining);
        string path = Path.Combine(Path.GetTempPath(), $"unit-order-{Guid.NewGuid():N}.jsonl");
        try
        {
            inputs.Write(path);
            var fromLog = GameSession.Start(definition, 42);
            var replayed = CommandLogService.Replay(path, fromLog);
            Assert.Null(replayed.FirstFailure); Assert.Equal(2, replayed.Accepted);
            StateAssert.Equal(session.Snapshot, fromLog.Snapshot);
        }
        finally { File.Delete(path); }
        EventAssert.Equal(inputs.Advance().Events, restored.AdvanceXun().Events);
    }

    [Fact]
    public void DelayedWaypointDeploymentPersistsAndReplaysAsRealUnit()
    {
        var definition = Fixture(); var session = GameSession.Start(definition, 42);
        var command = new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 7,
            new(MilitaryOrderKind.Move, new(32, 7), null))
            { DepartureDelayDays = 9, Waypoint = new(12, 2) };
        Assert.True(session.Execute(new("player"), command).Submission.Accepted);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var unit = Assert.Single(restored.Snapshot.Units);
        Assert.Equal(9, unit.DepartureDaysRemaining); Assert.Equal(command.Waypoint, unit.Waypoint);
        Assert.False(unit.HasEnteredDailyCycle);
        StateAssert.Equal(session.Snapshot, restored.Snapshot);
        var result = session.AdvanceXun();
        Assert.True(Assert.Single(session.Snapshot.Units).HasEnteredDailyCycle);
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Snapshot, restored.Snapshot);
    }

    [Fact]
    public void FirstInteractiveDayMarksTheUnitBeforeItsDepartureWaitExpires()
    {
        var session = GameSession.Start(Fixture(), 42);
        Assert.True(session.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 7,
            new(MilitaryOrderKind.Move, new(32, 7), null)) { DepartureDelayDays = 9 }).Submission.Accepted);
        var before = Assert.Single(session.Snapshot.Units);
        Assert.False(before.HasEnteredDailyCycle);
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new PrepareAdvanceOperation())).Disposition);
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new AdvanceDayOperation())).Disposition);
        var after = Assert.Single(session.Snapshot.Units);
        Assert.True(after.HasEnteredDailyCycle);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(8, after.DepartureDaysRemaining);
    }

    [Fact]
    public void InteractiveDaysPublishMovementBeforeTheXunEndsAndMatchBatch()
    {
        var basis = Fixture();
        var definition = basis with { Military = basis.Military! with
        {
            Width = 100, TerrainIds = Enumerable.Repeat(0, 300).ToImmutableArray(),
            Terrains = [new(0, 12, null)],
            Formations = [basis.Military.Formations[0] with { MovementBudget = 95 }, basis.Military.Formations[1]]
        } };
        var batch = GameSession.Start(definition, 42);
        var interactive = GameSession.Start(definition, 42);
        var deploy = new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 400, 7,
            new(MilitaryOrderKind.Move, new(402, 7), null));
        Assert.True(batch.Execute(new("player"), deploy).Submission.Accepted);
        Assert.True(interactive.Execute(new("player"), deploy).Submission.Accepted);
        var expected = batch.AdvanceXun();
        List<DomainEvent> events = [.. interactive.Apply(interactive.Request(new PrepareAdvanceOperation())).Events];
        for (int day = 2; day <= 11; day++)
        {
            var before = Assert.Single(interactive.Snapshot.Units);
            var pending = interactive.StartOperation(interactive.Request(new AdvanceDayOperation()));
            Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
            Assert.Equal(before, Assert.Single(interactive.Snapshot.Units));
            var movement = Assert.Single(pending.PreparedEvents.OfType<UnitMovedEvent>());
            Assert.NotEmpty(movement.Steps);
            Assert.Equal(movement.To, movement.Steps[^1]);
            Assert.Equal(movement.To, Assert.Single(pending.PreparedView.World.Units).Position);
            var result = pending.Complete();
            Assert.Equal(SessionDisposition.Accepted, result.Disposition);
            events.AddRange(result.Events);
            Assert.Equal(day, interactive.Snapshot.Clock.Day);
            Assert.NotEqual(before.Position, Assert.Single(interactive.Snapshot.Units).Position);
        }
        StateAssert.Equal(batch.Snapshot, interactive.Snapshot);
        EventAssert.Equal(expected.Events, events);
    }

    [Fact]
    public void TemporaryEngagementAndPendingPostActionSurviveSaveWithStrictFields()
    {
        var baseline = Fixture();
        var definition = baseline with
        {
            Forces = [baseline.Forces[0], new(2, "enemy", 2, 100)],
            Information = baseline.Information with { Corps = [..baseline.Information.Corps, new(2, 2, null, new(10000, 10000)) { IsRoot = true }] },
            Units = [new(700, 1, new(10, 7), 400) { FormationId = 7, Morale = 70,
                EngagementTargetId = 900, Order = new(MilitaryOrderKind.Move, new(20, 7), null), Policies = new(true, true, true, true) },
                new(900, 2, new(15, 7), 400) { FormationId = 7, Morale = 70, AwaitingPostAction = true }]
        };
        var session = GameSession.Start(definition, 42);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.Equal(900, restored.Snapshot.Units.Single(u => u.Id == 700).EngagementTargetId);
        Assert.True(restored.Snapshot.Units.Single(u => u.Id == 900).AwaitingPostAction);
        Assert.Equal(session.Snapshot.Units[0].Policies, restored.Snapshot.Units[0].Policies);
    }

    [Fact]
    public void ArrivalQuerySharesUnitForecastAndRemainderSurvivesSaveAndReplay()
    {
        var basis = Fixture();
        var definition = basis with { Military = basis.Military! with
        {
            Width = 100, TerrainIds = Enumerable.Repeat(0, 300).ToImmutableArray(),
            Terrains = [new(0, 12, null)],
            Formations = [basis.Military.Formations[0] with { MovementBudget = 95 }, basis.Military.Formations[1]]
        } };
        var session = GameSession.Start(definition, 42);
        Assert.True(session.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0,
            1, [1], 400, 7, new(MilitaryOrderKind.Move, new(402, 7), null))).Submission.Accepted);
        int id = Assert.Single(session.Snapshot.Units).Id;
        var view = session.View;
        var before = session.Capture();
        var texts = new San9.Content.Text.TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, new Dictionary<string, string>
        {
            ["officer"] = "甲", ["force"] = "甲势力", ["origin"] = "甲城", ["destination"] = "乙城"
        });
        using (var searches = new PathSearchDiagnostics())
        {
            var table = San9.Application.Presentation.OfficerCatalog.Read(view, texts, 2, null, null, 1);
            Assert.Equal(San9.Application.Presentation.CatalogCell.Unavailable,
                Assert.Single(table.Rows).Cells[Array.IndexOf(table.Columns, "到达预定")]);
            var detail = San9.Application.Presentation.OfficerDetails.Read(view, texts, 1);
            Assert.Equal("—", detail.Fields.SelectMany(f => f).Single(f => f.Label == "到达预定").Value);
            Assert.Equal(0, searches.Queries);
        }
        var estimate = view.UnitArrival(id);
        Assert.Equal(ArrivalEstimateStatus.Known, estimate.Status);
        using (var searches = new PathSearchDiagnostics())
        {
            Assert.Same(estimate, view.UnitArrival(id));
            Assert.Equal(0, searches.Queries);
        }
        StateAssert.Equal(before, session.Capture());
        session.AdvanceXun();
        Assert.Equal(2, Assert.Single(session.Snapshot.Units).MovementRemainder);
        Assert.Equal(estimate.Days - 10, session.View.UnitArrival(id).Days);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.Equal(2, Assert.Single(restored.Snapshot.Units).MovementRemainder);
        Assert.Equal(session.View.UnitArrival(id), restored.View.UnitArrival(id));
        EventAssert.Equal(session.AdvanceXun().Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    private static ScenarioInitialState Fixture() => new(ScenarioInitialState.CurrentSchemaVersion, "military-public", 190, 1, 1, 1,
        [new(1, "force", 1, 100)],
        [new(1, "origin", 1, 0, 1, 1000, 100, 100, 70, []) { Wounded = 123 }, new(2, "destination", 1, 7, 1, 100, 100, 100, 30, [])], [], [])
    {
        Officers = [new("officer", new(1, 1, 1, new(70, 70, 70, 70), false))],
        Military = new(8, 3, Enumerable.Repeat(0, 24).ToImmutableArray(), [new(0, 1, null)],
            [new(7, 1, 50, 10000, 5, new(1, 1), TravelMode.Land),
             new(70, 1, 50, 10000, 5, new(1, 1), TravelMode.Land)],
            [new(1, new(2, 7), new(1, 1)), new(2, new(37, 7), new(1, 1))]) { TransportFormations = new(70, null) }
    , Information = new([], [], [], [new San9.Core.Domain.CorpsState(1, 1, null, new(10000, 10000)) { IsRoot = true }], []) };

    [Fact]
    public void PublicCommandSurvivesSaveWithCurrentLocationQueries()
    {
        var definition = Fixture();
        var session = GameSession.Start(definition, 42);
        var command = new TransportUnitCommand(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence,
            1, [1], 400, 2, 200, 300) { Policies = new(true, false, true, false) };
        var identity = new PresentationIdentity(session.View);
        var dispatch = session.Execute(new("player"), command);
        Assert.True(dispatch.Submission.Accepted);
        foreach (var fact in dispatch.Events) identity.Apply(fact);
        var departing = identity.View;
        Assert.Equal(Assert.Single(session.Snapshot.Units), Assert.Single(departing.World.Units));
        Assert.Equal(command.Policies, Assert.Single(session.Snapshot.Units).Policies);
        Assert.Equal(1, Assert.Single(session.Snapshot.Units).CommanderId);
        var save = System.Text.Json.Nodes.JsonNode.Parse(SaveService.Encode(session))!;
        var savedUnit = save["session"]!["world"]!["units"]![0]!.AsObject();
        Assert.False(savedUnit.ContainsKey("memberOrder"));
        savedUnit["memberOrder"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { 1 });
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() =>
            SaveService.Decode(System.Text.Encoding.UTF8.GetBytes(save.ToJsonString()), definition)).Failure);
        var policies = new UnitPolicies(false, true, false, true);
        Assert.True(session.Execute(new("player"), new SetUnitPoliciesCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, Assert.Single(session.Snapshot.Units).Id, policies)).Submission.Accepted);
        Assert.Equal(123u, session.View.Settlements.Single(s => s.Id == 1).Wounded);
        Assert.NotNull(session.View.Officers[0].UnitId);
        Assert.Null(session.View.Officers[0].SettlementId);
        Assert.False(session.View.Officers[0].IsAvailable);
        List<DomainEvent> transportEvents = [.. session.AdvanceXun().Events];
        Assert.NotEmpty(session.Snapshot.Units);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.Equal(policies, Assert.Single(restored.Snapshot.Units).Policies);
        Assert.Equal(1, Assert.Single(restored.Snapshot.Units).CommanderId);
        Assert.Equal(123u, restored.View.Settlements.Single(s => s.Id == 1).Wounded);
        for (int i = 0; i < 4; i++)
        {
            var first = session.AdvanceXun();
            transportEvents.AddRange(first.Events);
            var second = restored.AdvanceXun();
            EventAssert.Equal(first.Events, second.Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
        }
        Assert.Empty(session.Snapshot.Units);
        var absorption = Assert.Single(transportEvents.OfType<UnitAbsorbedEvent>());
        Assert.Equal(2, absorption.SettlementId);
        foreach (var fact in transportEvents)
        {
            identity.Apply(fact);
            if (fact == absorption) break;
        }
        Assert.Empty(identity.View.World.Units);
        Assert.Equal(400u, Assert.Single(departing.World.Units).Soldiers);
        Assert.Equal(1, identity.View.Officers.Single(p => p.Id == 1).SettlementId);
        Assert.Equal(1, session.View.Officers[0].SettlementId);
        Assert.Null(session.View.Officers[0].UnitId);
        Assert.DoesNotContain(session.Snapshot.Simulation.Tasks, task => task.OfficerId == 1);
    }

    [Fact]
    public void ChangedTerrainCostsAllowSaveAndUnknownFormationRejectsRestoration()
    {
        var definition = Fixture();
        var session = GameSession.Start(definition, 42);
        Assert.True(session.Execute(new("player"), new DeployUnitCommand(
            Guid.NewGuid(), 1, 0, 1, [1], 400, 7, new(MilitaryOrderKind.Return, null, 2))).Submission.Accepted);
        byte[] saved = SaveService.Encode(session);
        var changed = definition with { Military = definition.Military! with { Terrains = [new(0, 2, null)] } };
        StateAssert.Equal(session.Capture(), SaveService.Decode(saved, changed).Capture());
        var capture = session.Capture();
        var invalid = capture with { World = capture.World with { Units = [capture.World.Units[0] with { FormationId = 900 }] } };
        Assert.Throws<ArgumentException>(() => GameSession.Restore(definition, invalid));
    }

    private static ScenarioInitialState ReinforcementFixture()
    {
        var baseline = Fixture();
        return baseline with
        {
            Forces = [baseline.Forces[0] with { LeaderId = 1 }],
            Settlements = [baseline.Settlements[0] with { Soldiers = 10000, CorpsId = 10 }, baseline.Settlements[1] with { CorpsId = 10 }],
            Officers = [baseline.Officers[0] with { State = baseline.Officers[0].State with { Status = OfficerStatus.Ruler } },
                baseline.Officers[0] with { State = baseline.Officers[0].State with { Id = 2, Status = OfficerStatus.Governor } }],
            Information = baseline.Information with { Corps = [new(10, 1, 2, new(10000, 10000)), new(11, 1, 1, new(10000, 10000)) { IsRoot = true }] }
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfusionBlocksAutomaticAndDelegatedDeploymentThroughSharedValidation(bool delegated)
    {
        var baseline = Fixture();
        var definition = delegated ? ReinforcementFixture() : baseline with
        {
            PlayerForceId = 2,
            Forces = [baseline.Forces[0], new(2, "player-force", 2, 100)],
            Information = baseline.Information with { Corps = [..baseline.Information.Corps, new(2, 2, null, new(10000, 10000)) { IsRoot = true }] },
            Settlements = [baseline.Settlements[0] with { Soldiers = 10000 }, baseline.Settlements[1]]
        };
        var session = GameSession.Start(definition, 42);
        var snapshot = session.Capture();
        session = GameSession.Restore(definition, snapshot with { World = snapshot.World with
        {
            Settlements = snapshot.World.Settlements.Select(s => s with
                { ConfusionDaysRemaining = s.Id == 1 ? 12 : 0, Soldiers = definition.Settlements.Single(p => p.Id == s.Id).Soldiers }).ToArray()
        } });
        if (!delegated) session.EndControl(new("player"));
        var seat = new ControlSeat(delegated ? "corps:10" : "ai:1", 1, ControllerKind.Automatic);
        var hash = session.Capture();
        Assert.IsType<WaitCommand>(LegacyMilitaryPlanner.Choose(session, seat, Guid.NewGuid()));
        StateAssert.Equal(hash, session.Capture());
        Assert.Empty(session.AdvanceXun().Events.OfType<UnitDeployedEvent>());
        Assert.Empty(session.AdvanceXun().Events.OfType<UnitDeployedEvent>());
        Assert.Empty(session.AdvanceXun().Events.OfType<UnitDeployedEvent>());
        Assert.Equal(0, session.Snapshot.Settlements.Single(s => s.Id == 1).ConfusionDaysRemaining);
        if (!delegated) session.EndControl(new("player"));
        var deployment = Assert.IsType<TransportUnitCommand>(LegacyMilitaryPlanner.Choose(session, seat, Guid.NewGuid()));
        var submitted = session.Execute(new(seat.ControllerId), deployment);
        Assert.True(submitted.Submission.Accepted);
        Assert.Single(submitted.Events.OfType<UnitDeployedEvent>());
    }

    [Fact]
    public void ExplicitCorpsReinforcementReplaysInFlight()
    {
        var definition = ReinforcementFixture();
        var session = GameSession.Start(definition, 42);
        var deployment = LegacyMilitaryPlanner.Choose(session, new("corps:10", 1, ControllerKind.Automatic), Guid.NewGuid());
        var first = session.Execute(new("corps:10"), deployment);
        Assert.True(first.Submission.Accepted);
        Assert.Single(first.Events.OfType<UnitDeployedEvent>());
        Assert.Equal(2900u, Assert.Single(session.Snapshot.Units).Soldiers);
        Assert.IsType<WaitCommand>(LegacyMilitaryPlanner.Choose(session, new("corps:10", 1, ControllerKind.Automatic), Guid.NewGuid()));
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var events = new List<DomainEvent>();
        for (int i = 0; i < 4; i++)
        {
            var result = session.AdvanceXun();
            EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
            events.AddRange(result.Events);
        }
        Assert.Empty(events.OfType<UnitDeployedEvent>());
        Assert.Single(events.OfType<UnitAbsorbedEvent>());
        Assert.Empty(session.Snapshot.Units);
        Assert.True(session.Snapshot.Settlements.Single(s => s.Id == 2).Soldiers >= 3000);
    }

    [Fact]
    public void AssistanceImmediatelyGrantsFieldOrderAuthorityWithoutRevokingAiAuthority()
    {
        var session = GameSession.Start(ReinforcementFixture(), 42);
        var deployment = LegacyMilitaryPlanner.Choose(session, new("corps:10", 1, ControllerKind.Automatic), Guid.NewGuid());
        Assert.True(session.Execute(new("corps:10"), deployment).Submission.Accepted);
        session.AdvanceXun();
        int unitId = Assert.Single(session.Snapshot.Units).Id;
        OrderUnitCommand Order() => new(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence,
            unitId, new(MilitaryOrderKind.Return, null, 1));
        SetUnitPoliciesCommand Policies() => new(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence, unitId, new(true, true, true, true));
        var before = session.Capture();
        Assert.False(session.Validate(new("player"), Order()).Accepted);
        Assert.True(session.Validate(new("corps:10"), Order()).Accepted);
        Assert.False(session.Validate(new("player"), Policies()).Accepted);
        Assert.True(session.Validate(new("corps:10"), Policies()).Accepted);
        StateAssert.Equal(before, session.Capture());
        session.ConfigureCompanion(new() { AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        Assert.True(session.Validate(new("corps:10"), Order()).Accepted);
        Assert.True(session.Validate(new("corps:10"), Policies()).Accepted);
        Assert.True(session.Execute(new("player"), Policies()).Submission.Accepted);
        Assert.True(session.Execute(new("player"), Order()).Submission.Accepted);
        Assert.Equal(1, Assert.Single(session.Snapshot.Units).Order!.SettlementId);
    }

    [Fact]
    public void AutomaticForceWithoutDelegatedCorpsStaysIdleAndScriptedPolicyIsReadOnly()
    {
        var baseline = Fixture();
        var definition = baseline with
        {
            PlayerForceId = 2,
            Forces = [baseline.Forces[0], new(2, "player-force", 2, 100)],
            Information = baseline.Information with { Corps = [..baseline.Information.Corps, new(2, 2, null, new(10000, 10000)) { IsRoot = true }] },
            Settlements = [baseline.Settlements[0] with { Soldiers = 10000 }, baseline.Settlements[1]]
        };
        var session = GameSession.Start(definition, 42);
        Assert.Empty(session.AdvanceXun().Events.OfType<UnitDeployedEvent>());
        var blocked = definition with { Military = definition.Military! with { BlockedCells = [new(4, 0), new(4, 1), new(4, 2)] } };
        var waiting = GameSession.Start(blocked, 42);
        waiting.EndControl(new("player"));
        var before = waiting.Capture();
        Assert.IsType<WaitCommand>(LegacyMilitaryPlanner.Choose(waiting, new("ai:1", 1, ControllerKind.Automatic), Guid.NewGuid()));
        StateAssert.Equal(before, waiting.Capture());
        Assert.Empty(waiting.AdvanceXun().Events.OfType<UnitDeployedEvent>());
    }
}
