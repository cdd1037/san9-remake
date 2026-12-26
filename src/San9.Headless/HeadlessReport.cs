using System.Diagnostics;
using San9.Application.AI;
using San9.Content.Scenarios;

namespace San9.Headless;

public sealed record HeadlessFailure(string Code, string Message, int? Line = null);
public sealed record ContentCoverage(int Forces, int Settlements, int Officers, int Units, int Corps, int Treasures, int Relations);
public sealed record EvaluationMachine(string Framework, string OperatingSystem, string Architecture, int LogicalProcessors);
public sealed record AiXunMeasurement(Core.Simulation.GameClock Clock, long Microseconds, long AllocatedBytes);
public sealed class AiWorkMeasurement(int corpsId, string work)
{
    public int CorpsId { get; } = corpsId;
    public string Work { get; } = work;
    public int Runs { get; set; }
    public long Attempts { get; set; }
    public long Submitted { get; set; }
    public long SubmittedTraining { get; private set; }
    public long SubmittedSearch { get; private set; }
    public long Rejected { get; private set; }
    public long EmptyPlans { get; private set; }
    // One report contributes once, regardless of how many commands it issued.
    public Dictionary<string, Dictionary<string, int>> Outcomes { get; } = [];
    public long TotalMicroseconds { get; set; }
    public long MaximumMicroseconds { get; set; }
    public long AllocatedBytes { get; set; }
    public long PathQueries { get; set; }
    public long PathSearches { get; set; }
    public long PathExpanded { get; set; }
    public long PathEndpointExpanded { get; set; }

    internal void Record(AiWorkReport report)
    {
        string outcome = report.Outcome.ToString(), end = report.End.ToString();
        if (!Outcomes.TryGetValue(outcome, out var reasons)) Outcomes[outcome] = reasons = [];
        reasons[end] = reasons.GetValueOrDefault(end) + 1;
        Runs++;
        Attempts += report.Attempts;
        Submitted += report.Submitted;
        SubmittedTraining += report.SubmittedTraining;
        SubmittedSearch += report.SubmittedSearch;
        Rejected += report.Rejected;
        EmptyPlans += report.EmptyPlans;
        long microseconds = report.ElapsedTimestampTicks * 1000000 / Stopwatch.Frequency;
        TotalMicroseconds += microseconds;
        MaximumMicroseconds = Math.Max(MaximumMicroseconds, microseconds);
        AllocatedBytes += report.AllocatedBytes;
        PathQueries += report.PathQueries;
        PathSearches += report.PathSearches;
        PathExpanded += report.PathExpanded;
        PathEndpointExpanded += report.PathEndpointExpanded;
    }
}

public sealed class HeadlessReport
{
    public string Goal { get; set; } = "G03";
    public string Policy { get; set; } = "replay";
    public Dictionary<string, int> Activities { get; set; } = [];
    public long ResourceShortfall { get; set; }
    public long SaturationLoss { get; set; }
    public string Mode { get; set; } = "unknown";
    public bool Success { get; set; }
    public string RulesVersion { get; init; } = Application.SessionProtocol.RulesVersion;
    public List<Application.RulesVersionWarning> RulesVersionWarnings { get; set; } = [];
    public ulong? Seed { get; set; }
    public string? CommandLog { get; set; }
    public string? EventLog { get; set; }
    public string? AttemptLog { get; set; }
    public long CompletedXun { get; set; }
    public string TerminationReason { get; set; } = "failure";
    public Core.Simulation.TerminalResult? Terminal { get; set; }
    public Core.Domain.EndingResult? Ending { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Application.Diagnostics.AttackComparison? AttackComparison { get; set; }
    public HeadlessFailure? FirstFailure { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int AcceptedOperations { get; set; }
    public int AlreadyProcessedOperations { get; set; }
    public int DevelopmentCommands { get; set; }
    public int WaitCommands { get; set; }
    public Dictionary<string, int> PersonnelEvents { get; set; } = [];
    public Dictionary<string, int> LifecycleEvents { get; set; } = [];
    public Dictionary<string, int> MilitaryEvents { get; set; } = [];
    public Dictionary<string, int> DiplomacyStrategyEvents { get; set; } = [];
    public int RestoreCount { get; set; }
    public ContentCoverage? Coverage { get; set; }
    public EvaluationMachine Machine { get; } = new(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount);
    public long BattleSoldierLoss { get; set; }
    public long BattleDead { get; set; }
    public long UnrecoveredSoldiers { get; set; }
    public string ProactiveAi { get; } = Application.AI.AiState.CurrentVersion;
    [System.Text.Json.Serialization.JsonPropertyName("originalAiXuns")]
    public List<AiXunMeasurement> AiXuns { get; } = [];
    [System.Text.Json.Serialization.JsonPropertyName("originalAiWorkCosts")]
    public List<AiWorkMeasurement> AiWorkCosts { get; } = [];
    private readonly Dictionary<(int Corps, AiWork Work), AiWorkMeasurement> _workCosts = [];

    internal void RecordWork(AiWorkReport report)
    {
        var key = (report.CorpsId, report.Work);
        if (!_workCosts.TryGetValue(key, out var cost))
        {
            _workCosts[key] = cost = new(report.CorpsId, report.Work.ToString());
            AiWorkCosts.Add(cost);
        }
        cost.Record(report);
    }

    public string Scope { get; set; } = "Session operations and AI work reports. Outcomes describe command acceptance. Subsequent events record gameplay effects.";
}
