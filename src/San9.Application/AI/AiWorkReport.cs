using San9.Content.Scenarios;

namespace San9.Application.AI;

public enum AiWorkOutcome { Skipped, NoAttempt, EmptyPlan, Rejected, PartiallyAccepted, Accepted }

/// <summary>Why evaluation ended. Completed makes no claim about the initial candidate set.</summary>
public enum AiWorkEnd
{
    Completed, Disabled, Permission, Calendar, NoOpponent, IneligibleOpponent, NoCandidates, NoActors,
    PreparationFailed, ReserveReached, AttemptsExhausted, ProbabilityFailed, AnalysisIncomplete
}

/// <summary>Submitted counts accepted commands. Empty plans consume attempts without submitting a command.</summary>
public sealed record AiWorkReport(int CorpsId, AiWork Work, AiWorkEnd End, int Attempts, int Submitted)
{
    public AiWorkOutcome Outcome => (Submitted, Rejected, EmptyPlans) switch
    {
        (> 0, > 0, _) => AiWorkOutcome.PartiallyAccepted,
        (> 0, _, _) => AiWorkOutcome.Accepted,
        (_, > 0, _) => AiWorkOutcome.Rejected,
        (_, _, > 0) => AiWorkOutcome.EmptyPlan,
        _ when End is AiWorkEnd.Disabled or AiWorkEnd.Permission or AiWorkEnd.Calendar => AiWorkOutcome.Skipped,
        _ => AiWorkOutcome.NoAttempt
    };

    // Subcounts of Submitted, including commands issued by the residual work.
    public int SubmittedTraining { get; internal init; } = Work == AiWork.Train ? Submitted : 0;
    public int SubmittedSearch { get; internal init; } = Work == AiWork.Search ? Submitted : 0;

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
