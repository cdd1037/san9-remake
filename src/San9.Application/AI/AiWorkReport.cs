using San9.Content.Scenarios;

namespace San9.Application.AI;

public enum AiWorkEnd { Permission, Calendar, NoCandidates, PreparationFailed, ReserveReached, AttemptsExhausted, ProbabilityFailed, AnalysisIncomplete }
public sealed record AiWorkReport(int CorpsId, AiWork Work, AiWorkEnd End, int Attempts, int Submitted)
{
    public long InputRevision { get; init; }
    public long ElapsedTimestampTicks { get; init; }
    public long AllocatedBytes { get; init; }
    public int EmptyPlans { get; init; }
    public int Rejected { get; init; }
    public int PathQueries { get; init; }
    public long PathSearches { get; init; }
    public long PathExpanded { get; init; }
    public long PathEndpointExpanded { get; init; }
}
