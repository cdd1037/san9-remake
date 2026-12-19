using San9.Application;
using San9.Application.Persistence;
using San9.Core.Simulation;

namespace San9.Tests;

internal sealed class CommandLogFixture(GameSession session)
{
    private readonly CommandLogHeader _header = CommandLogService.CreateHeader(session);
    private readonly List<SessionRequest> _requests = [];

    internal SessionResult Apply(SessionRequest request)
    {
        var result = session.Apply(request);
        if (result.Disposition == SessionDisposition.Accepted)
            _requests.Add(request);
        return result;
    }

    internal SessionCommandResult Execute(CommandContext context, GameCommand command)
    {
        var request = session.Request(new CommandOperation(command), context.ControllerId, command.CommandId);
        var result = session.Execute(context, command);
        if (result.Submission.Accepted)
            _requests.Add(request);
        return result;
    }

    internal SessionResult Advance() => Apply(session.Request(new AdvanceOperation()));

    internal void Write(string path) => CommandLogService.Write(path, _header, _requests);
}
