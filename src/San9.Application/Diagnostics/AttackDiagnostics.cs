using San9.Application.AI.Military;
using San9.Application.AI.Military.Offense;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Diagnostics;

/// <summary>Opt-in observations of a single force during synchronous planning. No extra forecasts or draws.</summary>
public sealed class AttackDiagnostics(int forceId)
{
    public int ForceId => forceId;
    private readonly List<AttackCandidate> candidates = [];
    private readonly List<AttackSubmission> submissions = [];
    public IReadOnlyList<AttackCandidate> Candidates => candidates;
    public IReadOnlyList<AttackSubmission> Submissions => submissions;

    internal AttackCandidate Consider(CorpsForces forces, SettlementState target, AttackRequestState? request = null,
        SettlementState? home = null)
    {
        var entry = new AttackCandidate(forces.World.Revision, forces.CorpsId, target.Id, target.Soldiers,
            request, home?.Id, home?.Soldiers);
        candidates.Add(entry);
        return entry;
    }

    internal void Submitted(int corpsId, AiWork work, DeployUnitCommand command, bool accepted, bool fromPending) =>
        submissions.Add(new(corpsId, work, command, accepted, fromPending));
}

public sealed record AttackSubmission(int CorpsId, AiWork Work, DeployUnitCommand Command, bool Accepted, bool FromPending);

public enum AttackAssessment
{
    SourceUnavailable, NoApproach, TooLate, InsufficientDepth, DemandMet, NoColumn,
    InsufficientWave, Proposed, FormationFailed, RouteRisk, Rejected, Accepted
}

// A campaign evaluates a pool of bases. A diplomatic request evaluates one base at a time.
public sealed record AttackCandidate(long Revision, int CorpsId, int TargetId, uint Garrison,
    AttackRequestState? Request, int? HomeId, uint? HomeSoldiers)
{
    public long? HomeThreat { get; internal set; }
    public long? Hold { get; internal set; }
    public long? Available { get; internal set; }
    // Initial survey only. Formation and scheduling can change the time of contact.
    public AttackForecast? Forecast { get; internal set; }
    public long? Demand { get; private set; }
    public long? Assigned { get; private set; }
    public long? Remaining { get; private set; }
    public long? Funds { get; private set; }
    public long? Planned { get; internal set; }
    public int? MarchDays { get; internal set; }
    public AttackAssessment Assessment { get; internal set; } = AttackAssessment.SourceUnavailable;

    internal void RecordDemand(long funds, long demand, long remaining, long? assigned = null)
    {
        Funds = funds;
        Demand = demand;
        Remaining = remaining;
        Assigned = assigned;
    }
}

public sealed record AttackForecast(int ArrivalDays, long KnownDefense, long PotentialRelief,
    long OwnSupport, long TotalSupport, long LossBeforeContact, long AdvantageGap, long MinimumGap, int BaseDemandPercent)
{
    internal static AttackForecast From(int days, TargetForecast forecast, AssaultNeed need, AssaultPolicy policy) =>
        new(days, forecast.KnownDefense, forecast.PotentialRelief, need.Support.Own, need.Support.Total,
            forecast.LossBeforeContact, need.Advantage, need.Minimum, policy.DemandPercent);
}
