using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

internal static class SearchSessionFixture
{
    internal static (GameSession Session, GameSession Restored, AdvanceXunResult Result) AdvanceAcrossSave(
        ScenarioInitialState definition, ulong seed, params int[] actors)
    {
        var session = GameSession.Start(definition, seed);
        foreach (int actor in actors)
        {
            var command = new SearchCommand(Guid.NewGuid(), 1, session.Snapshot.Simulation.NextSequence, [actor], 1);
            Assert.True(session.Execute(new("player"), command).Submission.Accepted);
        }

        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var result = session.AdvanceXun();
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        return (session, restored, result);
    }

    internal static SessionResult ApplyResponse(GameSession session, GameSession restored, RespondDailyTaskCommand answer)
    {
        var request = session.Request(new CommandOperation(answer), id: answer.CommandId);
        var result = session.Apply(request);
        var replay = restored.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(result.Disposition, replay.Disposition);
        EventAssert.Equal(result.Events, replay.Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        return result;
    }
}
