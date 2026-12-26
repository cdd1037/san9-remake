using San9.Tests;
using San9.Application.Presentation;
using San9.Application.Persistence;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class NaturalMortalitySessionTests
{
    [Theory]
    [InlineData("choose", 3)]
    [InlineData("decline", 2)]
    public void PlayerSuccessionResumesTheSameQuarterOnce(string option, int expectedLeader)
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with
        {
            OfficeRequestsEnabled = false,
            // Keep both heirs in service until the succession decision.
            Information = fixture.Information with { Relations = [new(1, 2, 100)] },
            Officers = [.. fixture.Officers.Select(p => p.State.Id == 1 ? p with { State = p.State with
                { Status = OfficerStatus.Ruler, BirthYear = 90 } } : p)]
        };
        var session = GameSession.Start(scenario, 190);
        for (int i = 0; i < 35; i++) session.AdvanceXun();
        var restored = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        var opening = session.AdvanceXun();
        EventAssert.Equal(opening.Events, restored.AdvanceXun().Events);
        Assert.DoesNotContain(opening.Events.OfType<StageCompletedEvent>(), e => e.Stage == ResolutionStage.QuarterUpdate);
        Assert.Equal(new[] { 2, 3 }, session.GetNaturalSuccessionPrompt()!.CandidateIds);
        var pending = session.Snapshot;
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);
        long sequence = pending.Simulation.NextSequence;
        Assert.Equal(CommandRejection.InvalidDecision, session.Execute(new("player"),
            new ChooseNaturalSuccessorCommand(Guid.NewGuid(), 1, sequence, 1, 4)).Submission.Rejection);
        StateAssert.Equal(pending, session.Snapshot);

        var presentation = CommandPresentation.Empty with
        {
            Decisions = new(new()
            {
                ["succession"] = new(DecisionWindowKind.VerticalChoice, new("prompt", []), [], [],
                    new() { ["choose"] = "选择", ["decline"] = "取消" })
            }, [])
        };
        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion, []) { Messages = new() { ["prompt"] = new([new MessageLiteral("继任")]) } };
        var draft = DecisionDraft.Read(session, texts, presentation)!;
        var answer = draft.Options.Single(o => o.Role == option).CreateCommand(Guid.NewGuid(), sequence, 3, 0);
        var request = session.Request(new CommandOperation(answer), "player", answer.CommandId);
        var replay = StrictJson.Deserialize<SessionRequest>(CanonicalJson.Encode(request));
        var result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        EventAssert.Equal(result.Events, restored.Apply(replay).Events);
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
        Assert.Equal(1, Assert.Single(result.Events.OfType<OfficerDiedEvent>()).OfficerId);
        Assert.Single(result.Events.OfType<StageCompletedEvent>(), e => e.Stage == ResolutionStage.QuarterUpdate);
        Assert.Equal(expectedLeader, session.Snapshot.Forces.Single(f => f.Id == 1).LeaderId);
        Assert.Equal(SimulationBoundary.Stable, session.Snapshot.Simulation.Boundary);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Fact]
    public void QuarterlyDeathUpdatesVisibilityAndRoundTripsSave()
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with { OfficeRequestsEnabled = false, Year = 190, Month = 1, Day = 1,
            Officers = fixture.Officers.Append(new OfficerInitialState("elder", new(9000, null,
                fixture.Settlements[0].Id, new(50, 50, 50, 50), false)
                { BirthYear = 90, Status = OfficerStatus.Free })).ToArray() };
        var session = GameSession.Start(scenario, 190);
        for (int i = 0; i < 35; i++) session.AdvanceXun();
        Assert.Contains(session.View.Officers, p => p.Id == 9000);
        var restored = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        var result = session.AdvanceXun();
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.Equal(9000, Assert.Single(result.Events.OfType<OfficerDiedEvent>()).OfficerId);
        Assert.DoesNotContain(session.View.Officers, p => p.Id == 9000);
        var after = SaveService.Decode(SaveService.Encode(session), scenario, GameSession.EngineFactory(scenario));
        Assert.Empty(after.InitialEvents);
        StateAssert.Equal(session.Capture(), after.Capture());

    }
}
