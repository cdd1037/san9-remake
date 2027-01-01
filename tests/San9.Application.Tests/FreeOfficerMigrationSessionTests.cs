using San9.Tests;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class FreeOfficerMigrationSessionTests
{
    private static ScenarioInitialState Scenario()
    {
        var fixture = G01ScenarioTests.Fixture();
        return fixture with
        {
            Settlements = [fixture.Settlements[0] with { X = 0, Y = 0 }, fixture.Settlements[1] with { X = 180, Y = 0 }],
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" },
            RegionCityIds = new() { [1] = 1, [2] = 2 }, CityConnections = [new(2, 1)],
            Officers = [.. fixture.Officers, new("free", new(9000, null, 2, new(50, 50, 50, 50), false)
                { Status = OfficerStatus.Free, BirthYear = 170 })]
        };
    }

    [Fact]
    public void MigrationPreservesRecruitmentAndRoundTripsSave()
    {
        var fixture = Scenario();
        var scenario = fixture with
        {
            Settlements = [.. fixture.Settlements, fixture.Settlements[0] with { Id = 3, X = 180, NameKey = "city.3" }],
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3 }, CityConnections = [new(3, 1)],
            Officers = [.. fixture.Officers.Select(p => p.State.Id == 9000 ? p with { State = p.State with { SettlementId = 3 } } : p)]
        };
        const ulong seed = 2UL;
        Assert.True(new StableRandom(StableRandom.DeriveSeed(seed, "personnel-free-migration")).NextUInt64() % 100 < 50);
        var session = GameSession.Start(scenario, seed);
        session.AdvanceXun(); session.AdvanceXun();
        var command = new RecruitOfficersCommand(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence, [2], 9000);
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new CommandOperation(command), "player", command.CommandId)).Disposition);
        Assert.Contains(session.Snapshot.Simulation.Tasks, t => t.Id == command.CommandId);
        var restored = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        var projected = new PresentationIdentity(session.View);
        var result = session.AdvanceXun();
        var migration = Assert.Single(result.Events.OfType<FreeOfficerMigratedEvent>());
        Assert.Equal((new GameClock(190, 2, 1), 9000, 3, 1), (migration.Clock, migration.OfficerId, migration.OriginId, migration.DestinationId));
        projected.Apply(migration);
        Assert.Equal(1, projected.View.Officers.Single(p => p.Id == 9000).SettlementId);
        Assert.DoesNotContain(result.Events.OfType<TaskCancelledEvent>(), e => e.TaskId == command.CommandId);
        Assert.Contains(session.Snapshot.Simulation.Tasks, t => t.Id == command.CommandId);
        Assert.Equal(1, session.Snapshot.Officers.Single(p => p.Id == 9000).SettlementId);
        Assert.Contains(session.View.Officers, p => p.Id == 9000);
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        var after = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        Assert.Empty(after.InitialEvents);
        StateAssert.Equal(session.Capture(), after.Capture());
    }

    [Fact]
    public void DisabledMigrationIsIndependentOfAppearance()
    {
        var scenario = Scenario() with { FreeOfficerMigrationEnabled = false, OfficeRequestsEnabled = false };
        var session = GameSession.Start(scenario, 190);
        for (int i = 0; i < 6; i++) Assert.Empty(session.AdvanceXun().Events.OfType<FreeOfficerMigratedEvent>());
        Assert.True(session.Snapshot.Simulation.AnnualAppearancesEnabled);
        Assert.False(session.Snapshot.Simulation.FreeOfficerMigrationEnabled);
        Assert.Equal(2, session.Snapshot.Officers.Single(p => p.Id == 9000).SettlementId);
        Assert.DoesNotContain(session.Snapshot.Simulation.RandomStreams, s => s.Name.StartsWith("personnel-free-migration"));

        var restored = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        Assert.False(restored.Snapshot.Simulation.FreeOfficerMigrationEnabled);
    }
}
