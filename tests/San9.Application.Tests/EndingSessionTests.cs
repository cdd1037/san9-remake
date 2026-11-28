using San9.Tests;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Persistence;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class EndingSessionTests
{
    internal static ScenarioInitialState Fixture() => G01ScenarioTests.Fixture() with
    {
        Terminal = new([1], 350),
        Ending = new([1], [2], [1], [1], [2], [1], []),
        Officers = G01ScenarioTests.Fixture().Officers.Concat(new[] {
            new OfficerInitialState("officer.7", new(7, 1, 1, new(90, 80, 80, 80), false)),
            new OfficerInitialState("officer.8", new(8, 1, 1, new(90, 80, 80, 80), false)) }).ToArray()
    };

    [Fact]
    public void VictoryPromptIncludesForceAndTreasureTacticsAfterSaveRestore()
    {
        var original = Fixture();
        var content = original with
        {
            Forces = original.Forces.Select(f => f with { ProvidedTactics = [0, 1] }).ToArray(),
            Officers = original.Officers.Select(o => o with { State = o.State with { LearnedTactics = [0] } }).ToArray(),
            Information = new([], [], [new(900, "treasure", 0, 0, 2)], original.Information.Corps,
                [new(900, new OfficerTreasurePlacement(2))])
        };
        var session = GameSession.Start(content, 1);
        var hash = session.Capture();
        var prompt = session.GetEndingPrompt()!;
        Assert.Equal(3, prompt.Officers.Single(o => o.Id == 2).LearnedTacticCount);
        Assert.All(prompt.Officers.Where(o => o.Id != 2), o => Assert.Equal(2, o.LearnedTacticCount));
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        Assert.Equal(prompt.Officers.ToArray(), restored.GetEndingPrompt()!.Officers.ToArray());
        Assert.All(restored.Snapshot.Officers, o => Assert.Equal([0], o.LearnedTactics.ToArray()));
        StateAssert.Equal(hash, session.Capture());
    }

    [Fact]
    public void VictoryChoicePersistsAndReplaysWithoutAdvancingWorld()
    {
        var content = Fixture();
        var session = GameSession.Start(content, 1);
        Assert.Equal(TerminalRoute.PlayerVictoryEnding, session.GetTerminalResult().Route);
        Assert.Equal(5, session.GetEndingPrompt()!.Officers.Length);
        Assert.Null(session.Ending);
        var snapshot = session.Snapshot;
        session = SaveService.Decode(SaveService.Encode(session), content, GameSession.EngineFactory(content));
        var request = session.Request(new EndingOperation(new(EndingPolicy.ContinentalExpansion, new(2, 3, 7, 8))));
        Assert.Equal(SessionDisposition.Accepted, session.Apply(request).Disposition);
        Assert.Equal(EndingOutcome.SouthernDynasty, session.Ending!.Outcome);
        Assert.Null(session.GetEndingPrompt());
        StateAssert.Equal(snapshot, session.Snapshot);
        Assert.Equal(snapshot.Clock, session.Snapshot.Clock);
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
        Assert.Equal(SessionDisposition.Rejected, session.Apply(session.Request(request.Operation)).Disposition);
        Assert.Equal(SessionRejection.Terminal, session.Apply(session.Request(new AdvanceOperation())).Rejection);
        var restored = SaveService.Decode(SaveService.Encode(session), content, GameSession.EngineFactory(content));
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.Equal(session.Ending, restored.Ending);
    }

    [Fact]
    public void InvalidCourtAndControllerLeaveSelectionAndWatermarkUntouched()
    {
        var session = GameSession.Start(Fixture(), 1);
        var hash = session.Capture();
        foreach (var selection in new[] { new EndingSelection(EndingPolicy.ContinentalExpansion, new(2, 2, 7, 8)),
            new(EndingPolicy.ContinentalExpansion, new(1, 3, 7, 8)), new((EndingPolicy)10, new(2, 3, 7, 8)),
            new(EndingPolicy.ContinentalExpansion, new(2, 3, 7, 99)) })
            Assert.Equal(SessionDisposition.Rejected, session.Apply(session.Request(new EndingOperation(selection))).Disposition);
        Assert.Equal(SessionDisposition.Rejected, session.Apply(session.Request(new EndingOperation(new(EndingPolicy.DomesticProsperity, new(2, 3, 7, 8))), "ai:2")).Disposition);
        StateAssert.Equal(hash, session.Capture());
    }

    [Fact]
    public void NonVictoryCannotSelectEndingAndSmallForceHasNoOfficeholderRequirement()
    {
        var content = Fixture() with { Terminal = new([2], 350) };
        var computerVictory = GameSession.Start(content, 1);
        Assert.Equal(TerminalRoute.ReturnToTitle, computerVictory.GetTerminalResult().Route);
        Assert.Null(computerVictory.GetEndingPrompt());
        Assert.Equal(SessionDisposition.Rejected, computerVictory.Apply(computerVictory.Request(new EndingOperation(new(EndingPolicy.DomesticProsperity, null)))).Disposition);
        var small = GameSession.Start(Fixture() with { Officers = G01ScenarioTests.Fixture().Officers }, 1);
        Assert.Equal(SessionDisposition.Accepted, small.Apply(small.Request(new EndingOperation(new(EndingPolicy.DomesticProsperity, null)))).Disposition);
        Assert.Equal(EndingOutcome.FallenState, small.Ending!.Outcome);
    }

    [Fact]
    public void ContentReferencesAreValidatedAndRequiredInSerializedContent()
    {
        var content = Fixture();

        Assert.Throws<InvalidDataException>(() => (content with { Terminal = new([999], 350) }).Validate());
        Assert.Throws<InvalidDataException>(() => (content with { Ending = content.Ending! with { CulturalTreasureIds = [999] } }).Validate());
        var json = JsonSerializer.SerializeToNode(content, ScenarioContentFiles.DataJsonOptions)!;
        json.AsObject().Remove("ending");
        Assert.Throws<JsonException>(() => json.Deserialize<ScenarioInitialState>(ScenarioContentFiles.DataJsonOptions));
    }

    [Fact]
    public void TerminalOutcomeRemainsCommittedAcrossChangedVictoryAndEndingRules()
    {
        var content = Fixture();
        var session = GameSession.Start(content, 1);
        Assert.Equal(1, session.Snapshot.Simulation.TerminalWinnerId);
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(
            new EndingOperation(new(EndingPolicy.ContinentalExpansion, new(2, 3, 7, 8))))).Disposition);
        byte[] saved = SaveService.Encode(session);
        var revised = content with { Terminal = new([2], 350), Ending = null };
        foreach (var restored in new[] { SaveService.Load(saved, revised), SaveService.Decode(saved, revised) })
        {
            Assert.Equal(1, restored.GetTerminalResult().WinningForceId);
            Assert.Equal(TerminalRoute.PlayerVictoryEnding, restored.GetTerminalResult().Route);
            Assert.Equal(session.Ending, restored.Ending);
            Assert.Null(restored.GetEndingPrompt());
        }

        var legacy = JsonNode.Parse(saved)!.AsObject();
        Assert.True(legacy["session"]!["world"]!["simulation"]!.AsObject().Remove("terminalWinnerId"));
        Assert.True(legacy["session"]!["ending"]!.AsObject().Remove("result"));
        var recovered = SaveService.Decode(JsonSerializer.SerializeToUtf8Bytes(legacy), content with { Terminal = revised.Terminal });
        Assert.Equal(1, recovered.GetTerminalResult().WinningForceId);
        Assert.Equal(session.Ending, recovered.Ending);

        var snapshot = session.Capture();
        var unknown = GameSession.Restore(revised, snapshot with
        {
            World = snapshot.World with { Simulation = snapshot.World.Simulation with { TerminalWinnerId = null } },
            History = [], Ending = null
        });
        Assert.Equal(new TerminalResult(TerminalRoute.ReturnToTitle, "conquest", null), unknown.GetTerminalResult());

        var limit = GameSession.Start(content with { Terminal = new([1, 2], 190) }, 1);
        Assert.Equal("time-limit", limit.GetTerminalResult().Reason);
        Assert.Equal("time-limit", SaveService.Load(SaveService.Encode(limit), content).GetTerminalResult().Reason);
    }

    [Fact]
    public void RestoreRejectsForgedEndingAndContradictoryTerminalResult()
    {
        var content = Fixture();
        var session = GameSession.Start(content, 1);
        var saved = session.Capture();
        Assert.Throws<ArgumentException>(() => GameSession.Restore(content, saved with
        { Ending = new(EndingPolicy.ContinentalExpansion, new(2, 3, 7, 99)) }));
        Assert.Throws<ArgumentException>(() => GameSession.Restore(content, saved with
        { World = saved.World with { Simulation = saved.World.Simulation with { TerminalReason = "time-limit" } } }));
        Assert.Throws<ArgumentException>(() => GameSession.Restore(content, saved with
        { World = saved.World with { Simulation = saved.World.Simulation with { TerminalReason = "unknown-reason" } } }));
        var activeContent = content with { Terminal = new([1, 2], 350) };
        var active = GameSession.Start(activeContent, 1).Capture();
        Assert.Throws<ArgumentException>(() => GameSession.Restore(activeContent, active with
        { Ending = new(EndingPolicy.ContinentalExpansion, new(2, 3, 7, 8)) }));
    }
}
