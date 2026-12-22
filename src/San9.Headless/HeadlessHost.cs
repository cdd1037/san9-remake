using San9.Application.Diagnostics;
using San9.Core.Diagnostics;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using San9.Application;
using San9.Application.Persistence;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Mod.Hosting;

namespace San9.Headless;

public sealed class HeadlessHost
{
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly HeadlessReport _report = new();
    private GameSession? _session;
    private string? _reportPath;
    private (string Root, ScenarioContentManifest Manifest)? _package;
    private PlayerContentPaths? _player;
    private ModRuntime? _mods;
    private GameClock _started;

    private HeadlessHost(TextWriter output, TextWriter error) { _output = output; _error = error; }

    public static int Run(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error) => new HeadlessHost(output, error).Execute(args);

    private int Execute(string[] args)
    {
        var timer = Stopwatch.StartNew();
        int exitCode = 0;
        try
        {
            var options = Parse(args);
            using var environment = ValidatePathsAndStartMods(args[0], options);
            _report.Mode = args[0];
            if (_report.Mode == "verify")
            {
                string output = Path.GetFullPath(Required(options, "output"));
                _reportPath = Path.Combine(output, "report.json");
                Verify(options, output);
            }
            else
            {
                _reportPath = Path.GetFullPath(Required(options, "report"));
                if (_report.Mode == "compare-attack") CompareAttack(options);
                else Replay(options);
            }
            _report.Success = true;
        }
        catch (UsageException error) { exitCode = Fail(2, "usage", error); }
        catch (ContentException error) { exitCode = Fail(3, "content", error); }
        catch (SaveException error) { exitCode = Fail(4, "save-" + error.Failure, error); }
        catch (CommandLogException error) { exitCode = Fail(5, "replay", error, error.Line); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { exitCode = Fail(6, "io", error); }
        catch (VerificationException error) { exitCode = Fail(7, "verification", error); }
        catch (Exception error) { exitCode = Fail(8, "unexpected", error); }
        finally
        {
            _mods?.Dispose();
            if (_session is not null)
            {
                _report.RulesVersionWarnings = _report.RulesVersionWarnings.Union(_session.RulesVersionWarnings).ToList();
                _report.Seed = _session.Snapshot.Simulation.InitialSeed;
                _report.Terminal = _session.GetTerminalResult();
                _report.Ending = _session.Ending;
                if (_started != default) _report.CompletedXun = (_session.Snapshot.Clock.DayNumber - _started.DayNumber) / 10;
                _report.Coverage = new(_session.Snapshot.Forces.Count, _session.Snapshot.Settlements.Count,
                    _session.Snapshot.Officers.Count, _session.Snapshot.Units.Count, _session.Snapshot.Corps.Count,
                    _session.Snapshot.Treasures.Count, _session.Snapshot.Relations.Count);
            }
            _report.ElapsedMilliseconds = timer.ElapsedMilliseconds;
            foreach (var warning in _report.RulesVersionWarnings) _error.WriteLine(warning.Message);
            if (_reportPath is not null)
            {
                try { Write(_reportPath, CanonicalJson.Encode(_report)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { exitCode = Fail(6, "report-io", error); }
            }
            _output.WriteLine(CanonicalJson.Text(_report));
        }
        return exitCode;
    }

    private int Fail(int code, string category, Exception error, int? line = null)
    {
        _report.Success = false;
        _report.TerminationReason = "failure";
        _report.FirstFailure ??= new(category, error.Message + (error.InnerException is null ? "" : " " + error.InnerException.Message), line);
        return code;
    }

    private void Replay(Dictionary<string, string> options)
    {
        var definition = Content(options);
        string log = Path.GetFullPath(Required(options, "log"));
        _report.CommandLog = log;
        var header = CommandLogService.ReadHeader(log);
        if (header.ScenarioId != definition.ScenarioId || header.ContentSetId != definition.ContentSetId)
            throw new CommandLogException(1, "Log requires a different scenario or content set.");
        try
        {
            header.Definitions.Validate(definition);
            header.AiPolicy.Validate(definition.Officers.Select(o => o.State.Id).Concat(header.Definitions.OfficerIds).ToHashSet(), definition.Military);
            if ((!header.Definitions.OfficerIds.IsEmpty || !header.Definitions.Forces.IsEmpty) && !options.ContainsKey("load") && !options.ContainsKey("restore"))
                throw new UsageException("Command scripts with added definitions require a starting save via --restore or --load.");
            definition = definition with { AiPolicy = header.AiPolicy };
            _session = options.TryGetValue("load", out string? load) ? SaveService.Load(load, definition) :
                options.TryGetValue("restore", out string? restore) ? SaveService.Read(restore, definition) :
                GameSession.Start(definition, header.Seed, header.ComputerDamageBonusPercent, battleDeathsEnabled: header.BattleDeathsEnabled,
                    playerForceController: header.PlayerForceController, settings: header.NewGame, playerForceIds: header.PlayerForceIds);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        { throw new CommandLogException(1, "Invalid command log configuration.", error); }
        _session.ConfigureCompanion(header.Companion);
        _started = _session.Snapshot.Clock;
        using var events = new HeadlessEventLog(Path.ChangeExtension(_reportPath!, ".events.jsonl"), _report);
        var result = CommandLogService.Replay(log, _session, events.Record);
        events.Commit();
        _report.AcceptedOperations = result.Accepted;
        _report.AlreadyProcessedOperations = result.AlreadyProcessed;
        _report.WaitCommands = result.Attempts.Count(a => a.Disposition == SessionDisposition.Accepted && a.Request?.Operation is CommandOperation { Command: WaitCommand });
        _report.AttemptLog = Path.ChangeExtension(_reportPath!, ".attempts.jsonl");
        AtomicFile.WriteLines(_report.AttemptLog, result.Attempts.Select(a => CanonicalJson.Encode(a)));
        if (options.TryGetValue("save", out string? save)) SaveService.Write(save, _session);
        if (result.FirstFailure is not null)
            throw new CommandLogException(result.FirstFailure.Line, "Operation rejected: " + result.FirstFailure.Rejection);
        _report.TerminationReason = _session.Snapshot.Simulation.TerminalReason ?? "log-complete";
    }

    private void CompareAttack(Dictionary<string, string> options)
    {
        int Id(string key) => int.TryParse(Required(options, key), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            ? id : throw new UsageException("Invalid identifier: " + key);
        int force = Id("force"), target = Id("target"), xuns = XunCount(options);
        var definition = Content(options);
        _session = SaveService.Read(Required(options, "restore"), definition);
        _report.Policy = "autonomous";
        _report.Scope = "Compare one selected regular attack against deferring its batch. Outcomes are branch-specific.";
        try { _report.AttackComparison = AttackComparison.Run(definition, _session.Capture(), force, target, xuns); }
        catch (InvalidOperationException error) { throw new VerificationException(error.Message); }
        var comparison = _report.AttackComparison;
        _report.CompletedXun = Math.Min(comparison.Baseline.Days, comparison.Deferred.Days) / 10;
        _report.TerminationReason = "compared";
    }

    private static int XunCount(Dictionary<string, string> options)
    {
        int xuns = options.TryGetValue("xuns", out var value) && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed :
            options.ContainsKey("xuns") ? throw new UsageException("Invalid xun count.") : 36;
        if (xuns <= 0) throw new UsageException("Xun count must be positive.");
        return xuns;
    }

    private void Verify(Dictionary<string, string> options, string output)
    {
        int xuns = XunCount(options);
        ulong seed = options.TryGetValue("seed", out var value) && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedSeed) ? parsedSeed :
            options.ContainsKey("seed") ? throw new UsageException("Invalid seed.") : 190UL;
        if (options.TryGetValue("strategy", out var strategy) && strategy is not ("simple" or "autonomous")) throw new UsageException("Unknown strategy.");
        bool autonomous = strategy == "autonomous";
        _report.Policy = strategy ?? "scripted";
        var definition = Content(options);
        _session = GameSession.Start(definition, seed,
            playerForceController: autonomous ? ControllerKind.Automatic : ControllerKind.Player);
        var commandHeader = CommandLogService.CreateHeader(_session);
        List<SessionRequest> requests = [];
        _started = _session.Snapshot.Clock;
        var restored = GameSession.Restore(definition, _session.Capture());
        Directory.CreateDirectory(output);
        File.Delete(Path.Combine(output, "divergence.json"));
        SaveService.Write(Path.Combine(output, "initial.save.json"), _session);
        using var events = new HeadlessEventLog(Path.Combine(output, "events.jsonl"), _report);
        List<object> checkpoints = [];
        long xunTicks = 0, xunAllocation = 0;
        var workCosts = new Dictionary<(int Corps, string Work), AiWorkMeasurement>();
        void Compare(SessionRequest request)
        {
            long tick = Stopwatch.GetTimestamp(), allocation = GC.GetAllocatedBytesForCurrentThread();
            var a = _session.Apply(request);
            xunTicks += Stopwatch.GetTimestamp() - tick;
            xunAllocation += GC.GetAllocatedBytesForCurrentThread() - allocation;
            foreach (var work in _session.LastAiWork)
            {
                var key = (work.CorpsId, work.Work.ToString());
                if (!workCosts.TryGetValue(key, out var cost))
                {
                    workCosts[key] = cost = new(work.CorpsId, key.Item2);
                    _report.AiWorkCosts.Add(cost);
                }
                long microseconds = work.ElapsedTimestampTicks * 1000000 / Stopwatch.Frequency;
                cost.Runs++;
                cost.Attempts += work.Attempts;
                cost.Submitted += work.Submitted;
                cost.TotalMicroseconds += microseconds;
                cost.MaximumMicroseconds = Math.Max(cost.MaximumMicroseconds, microseconds);
                cost.AllocatedBytes += work.AllocatedBytes;
                cost.PathQueries += work.PathQueries;
                cost.PathSearches += work.PathSearches;
                cost.PathExpanded += work.PathExpanded;
                cost.PathEndpointExpanded += work.PathEndpointExpanded;
            }
            var b = restored.Apply(request);
            var difference = SessionDiagnostics.Compare(_session, restored);
            var eventDifference = EventDiagnostics.Compare(a.Events, b.Events);
            if (a.Disposition != SessionDisposition.Accepted || b.Disposition != SessionDisposition.Accepted ||
                difference is not null || eventDifference is not null)
            {
                Write(Path.Combine(output, "divergence.json"), CanonicalJson.Encode(new
                    { request, continuous = a, restored = b }));
                throw new VerificationException($"Operation {request.Sequence}: continuous {a.Disposition}/{a.Rejection}, restored {b.Disposition}/{b.Rejection}; " +
                    $"state difference={difference}; event difference={eventDifference}.");
            }
            requests.Add(request);
            _report.AcceptedOperations++;
            if (request.Operation is CommandOperation { Command: WaitCommand }) _report.WaitCommands++;
            foreach (var entry in a.Events) events.Record(entry);
        }
        void Checkpoint(string reason)
        {
            SaveService.Write(Path.Combine(output, "checkpoint.save.json"), restored);
            restored = SaveService.Read(Path.Combine(output, "checkpoint.save.json"), definition);
            RequireEqual(_session.Capture(), restored.Capture(), "Restored session differs from continuous session");
            if (restored.InitialEvents.Count != 0) throw new VerificationException("Restore repeated initial preparation.");
            _report.RestoreCount++;
            checkpoints.Add(new { reason, clock = restored.Snapshot.Clock, operationCount = restored.NextOperationSequence });
        }
        if (_session.View.PlayerForceId is not null)
            Compare(_session.Request(new ChronicleOperation($"Headless {_report.Policy} verification")));
        bool firstCommand = true;
        for (int xun = 0; xun < xuns && _session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal; xun++)
        {
            xunTicks = 0;
            xunAllocation = 0;
            foreach (var seat in _session.Snapshot.Simulation.Controls)
            {
                if (_session.Snapshot.Simulation.Boundary == SimulationBoundary.Terminal) break;
                if (seat.Kind == ControllerKind.Automatic)
                {
                    Compare(_session.Request(new EndControlOperation(), seat.ControllerId));
                    continue;
                }
                var planned = _session.Request(new EndControlOperation(), seat.ControllerId);
                Compare(planned with { Operation = new CommandOperation(_session.ChooseDomesticCommand(seat, planned.Id, xun, !options.ContainsKey("strategy"))) });
                if (firstCommand) { Checkpoint("first-command"); firstCommand = false; }
                Compare(_session.Request(new EndControlOperation(), seat.ControllerId));
            }
            if (_session.Snapshot.Simulation.Boundary != SimulationBoundary.Terminal)
                Compare(_session.Request(new AdvanceOperation()));
            if (autonomous && _session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                throw new VerificationException("Autonomous policy left an unanswered decision.");
            bool answeredDecision = false;
            while (_session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
            {
                answeredDecision = true;
                var state = _session.Snapshot.Simulation;
                int force = state.PendingSniping?.RespondingForceId ?? state.PendingCapturedRuler?.CaptorId ?? state.PendingDuel?.RespondingForceId ?? state.PendingTacticStudy?.RespondingForceId ?? state.PendingTraining?.ForceId ?? state.PendingExecutionSuccession?.RespondingForceId ?? state.PendingDailyTask?.RespondingForceId ?? state.PendingEvent!.RespondingForceId;
                var seat = state.Controls.Single(c => c.ForceId == force);
                var request = _session.Request(new EndControlOperation(), seat.ControllerId);
                GameCommand answer;
                if (_session.GetSnipingSuccessionPrompt() is { } sniping)
                    answer = new ChooseSnipingSuccessorCommand(request.Id, force, state.NextSequence, sniping.RulerId, sniping.CandidateIds[0]);
                else if (_session.GetDuelSuccessionPrompt() is { } duel)
                    answer = new ChooseDuelSuccessorCommand(request.Id, force, state.NextSequence, duel.RulerId, duel.CandidateIds[0]);
                else if (state.PendingTraining is { } training)
                    answer = new ChooseTrainingCommand(request.Id, force, state.NextSequence, training.Choice, training.Options[0]);
                else if (_session.GetTacticStudyPrompt() is { } study)
                    answer = new ChooseTacticStudentCommand(request.Id, force, state.NextSequence, study.CityId, study.CandidateIds[0]);
                else if (_session.GetCapturedRulerPrompt() is { } captive)
                    // This is the verification policy, not an implicit answer on behalf of a player.
                    answer = new ChooseCapturedRulerDispositionCommand(request.Id, force, state.NextSequence, captive.RulerId, CapturedRulerAction.Release);
                else if (_session.GetExecutionSuccessionPrompt() is { } succession)
                    answer = new ChooseExecutionSuccessorCommand(request.Id, force, state.NextSequence, succession.RulerId, succession.CandidateIds[0]);
                else if (_session.GetNaturalSuccessionPrompt() is { } natural)
                    answer = new ChooseNaturalSuccessorCommand(request.Id, force, state.NextSequence, natural.RulerId, natural.CandidateIds[0]);
                else if (state.PendingDailyTask is { } daily)
                {
                    var task = state.Tasks.Single(t => t.Id == daily.RemainingTaskIds[0]);
                    // The verification policy explicitly declines negotiations; the session never answers for a player.
                    answer = new RespondDailyTaskCommand(request.Id, force, state.NextSequence, task.Id, task.ResolutionStep, false);
                }
                else if (_session.GetEmperorTransferPrompt() is { } emperor)
                    answer = new RespondEmperorTransferCommand(request.Id, force, state.NextSequence,
                        emperor.EmperorId, emperor.CityId, EmperorTransferChoice.Support);
                else if (_session.GetCountryTitlePrompt() is { } title)
                    answer = new ChooseCountryTitleCommand(request.Id, force, state.NextSequence, title.CandidateIds[0]);
                else if (_session.GetOfficeRequestPrompt() is { } officeRequest)
                    answer = new RespondOfficeRequestCommand(request.Id, force, state.NextSequence, officeRequest.OfficerId, EventChoice.Accept);
                else answer = new AllianceParticipationCommand(request.Id, force, state.NextSequence, ((AllianceEventSession)state.PendingEvent!).Proposal.TargetForceId, true);
                Compare(request with { Operation = new CommandOperation(answer) });
            }
            if (answeredDecision) Checkpoint("after-player-decisions");
            _report.AiXuns.Add(new(_session.Snapshot.Clock, xunTicks * 1000000 / Stopwatch.Frequency, xunAllocation));
            if (xun % 5 == 0 || _session.Snapshot.Clock is { Month: 12, Day: 21 }) Checkpoint("stable-period");
            if (_session.View.Year != restored.View.Year || _session.View.Day != restored.View.Day ||
                !_session.Records.SequenceEqual(restored.Records) || !_session.Chronicle.SequenceEqual(restored.Chronicle))
                throw new VerificationException("Restored application query or records differ.");
        }
        if (!autonomous && _report.DevelopmentCommands == 0) throw new VerificationException("Scenario executed no development commands.");
        RequireEqual(_session.Capture(), restored.Capture(), "Final sessions differ");
        SaveService.Write(Path.Combine(output, "continuous.save.json"), _session);
        SaveService.Write(Path.Combine(output, "restored.save.json"), restored);
        if (!File.ReadAllBytes(Path.Combine(output, "continuous.save.json")).SequenceEqual(File.ReadAllBytes(Path.Combine(output, "restored.save.json"))))
            throw new VerificationException("Canonical save files differ.");
        _report.CommandLog = Path.Combine(output, "commands.jsonl");
        CommandLogService.Write(_report.CommandLog, commandHeader, requests);
        Write(Path.Combine(output, "checkpoints.json"), CanonicalJson.Encode(checkpoints));
        var replayed = SaveService.Read(Path.Combine(output, "initial.save.json"), definition);
        events.VerifyReplay(_report.CommandLog, replayed);
        RequireEqual(_session.Capture(), replayed.Capture(), "Exported log replay state differs");
        var duplicate = CommandLogService.Replay(_report.CommandLog, restored);
        if (duplicate.FirstFailure is not null || duplicate.AlreadyProcessed != _session.NextOperationSequence || duplicate.Events.Length != 0)
            throw new VerificationException("Duplicate log prefix changed the session.");
        RequireEqual(_session.Capture(), restored.Capture(), "Duplicate log prefix changed state");
        events.Commit();
        _report.AlreadyProcessedOperations = duplicate.AlreadyProcessed;
        _report.TerminationReason = _session.Snapshot.Simulation.TerminalReason ?? "requested-xuns";
    }

    private static void RequireEqual(SessionSnapshot expected, SessionSnapshot actual, string message)
    {
        if (SessionDiagnostics.Compare(expected, actual) is { } difference)
            throw new VerificationException($"{message}: {difference.Path}, expected {difference.Expected}, actual {difference.Actual}.");
    }

    private ScenarioInitialState Content(Dictionary<string, string> options)
    {
        try
        {
            var definition = options.ContainsKey("fixture") ? ScenarioFixture.Create() :
                _package is { } package ? ScenarioDataFiles.LoadScenarioAsync(package.Root, package.Manifest, player: _player).GetAwaiter().GetResult() :
                JsonSerializer.Deserialize<ScenarioInitialState>(File.ReadAllText(Required(options, "scenario"), Encoding.UTF8), ScenarioContentFiles.DataJsonOptions)
                    ?? throw new JsonException("Null scenario.");
            if (definition.Trainees is not null && _player is not null && _package is { } active)
            {
                var catalog = ContentCatalogFiles.LoadBaseAsync(active.Root).GetAwaiter().GetResult();
                string textures = PackageFiles.Resolve(active.Root, catalog.Textures);
                string portraits = Path.Combine(_mods!.Workspace, "portrait-packs", "my-portraits");
                if (File.Exists(Path.Combine(portraits, "portraits.json")) || PackageFiles.Exists(Path.Combine(textures, "mod-assets", "order.json")))
                {
                    var artwork = TexturePackageFiles.LoadAsync(textures, portraitPackRoot: portraits).GetAwaiter().GetResult();
                    definition = San9.Content.Images.PortraitCatalog.ApplyTo(definition, artwork.Portraits);
                }
            }
            if (options.TryGetValue("scenario-id", out var scenarioId) && definition.ScenarioId != scenarioId)
                throw new InvalidDataException($"Catalog scenario {scenarioId} resolves to {definition.ScenarioId}.");
            if (options.TryGetValue("player-force", out var force))
            {
                if (!int.TryParse(force, CultureInfo.InvariantCulture, out int id)) throw new ArgumentException("Invalid player force.");
                definition = definition with { PlayerForceId = id };
            }
            definition.Validate();
            return definition;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException)
        { throw new ContentException("Invalid scenario content.", error); }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("run" or "verify" or "compare-attack"))
            throw new UsageException("Use verify --output DIR [--xuns N] [--seed N] [--strategy simple|autonomous], compare-attack --restore PATH --force ID --target ID [--xuns N] --report PATH, or run --log PATH --report PATH [--load PATH|--restore PATH] [--save PATH]. Select --fixture, --scenario PATH, --content-package DIR or --content-root DIR --scenario-id ID. Optional --user-data-root DIR [--mod-profile NAME|--no-mods].");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] sources = ["fixture", "scenario", "content-package", "content-root"];
        string[] modeOptions = args[0] switch
        {
            "verify" => ["output", "xuns", "seed", "strategy", "player-force"],
            "compare-attack" => ["restore", "force", "target", "xuns", "report"],
            _ => ["log", "report", "load", "restore", "save", "player-force"]
        };
        string[] allowed = [.. sources, .. modeOptions, "scenario-id", "user-data-root", "mod-profile", "no-mods"];
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException("Expected named option.");
            string key = args[i][2..];
            if (!allowed.Contains(key) || values.ContainsKey(key)) throw new UsageException("Unknown or duplicate option: " + key);
            if (key is "fixture" or "no-mods") values.Add(key, "true");
            else
            {
                if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException("Missing value: " + key);
                values.Add(key, args[i]);
            }
        }
        if (sources.Count(values.ContainsKey) != 1) throw new UsageException("Select exactly one scenario source.");
        if (values.ContainsKey("content-root") != values.ContainsKey("scenario-id"))
            throw new UsageException("--content-root and --scenario-id must be used together.");
        if (values.ContainsKey("mod-profile") && (!values.ContainsKey("user-data-root") || values.ContainsKey("no-mods")))
            throw new UsageException("--mod-profile requires --user-data-root and conflicts with --no-mods.");
        if (values.ContainsKey("load") && values.ContainsKey("restore")) throw new UsageException("Select player load or exact restoration, not both.");
        return values;
    }

    private IDisposable? ValidatePathsAndStartMods(string mode, Dictionary<string, string> options)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var outputs = new Dictionary<string, string>(comparer);
        if (mode == "verify")
        {
            string directory = Path.GetFullPath(Required(options, "output"));
            foreach (string file in new[] { "report.json", "divergence.json", "initial.save.json", "checkpoint.save.json",
                "continuous.save.json", "restored.save.json", "commands.jsonl", "events.jsonl", "checkpoints.json" })
                outputs.Add(Path.Combine(directory, file), file);
        }
        else
        {
            string report = Path.GetFullPath(Required(options, "report"));
            outputs.Add(report, "report");
            if (mode == "run" && (!outputs.TryAdd(Path.ChangeExtension(report, ".events.jsonl"), "events") ||
                !outputs.TryAdd(Path.ChangeExtension(report, ".attempts.jsonl"), "attempts")))
                throw new UsageException("Report path conflicts with a diagnostic output.");
        }
        if (options.TryGetValue("save", out var save) && !outputs.TryAdd(Path.GetFullPath(save), "save"))
            throw new UsageException("Output paths must be distinct.");
        foreach (string key in new[] { "scenario", "log", "load", "restore" })
            if (options.TryGetValue(key, out var input) && outputs.TryGetValue(Path.GetFullPath(input), out var output) &&
                !(key is "load" or "restore" && output == "save"))
                throw new UsageException("Output would overwrite an input: " + key);
        try
        {
            string? root = null;
            if (options.TryGetValue("content-package", out var package))
            {
                _package = ValidatePackageOutputs(Path.GetFullPath(package), outputs);
                root = _package.Value.Root;
            }
            if (options.TryGetValue("content-root", out var catalog))
                root = Path.GetFullPath(catalog);
            if (root is not null && (catalog is not null || options.ContainsKey("user-data-root")))
                ProtectDirectory(root, outputs);
            if (options.TryGetValue("user-data-root", out var user))
            {
                foreach (string name in new[] { "mods", "mod-cache", "mod-workspaces", "mod-profiles.json" })
                    ProtectDirectory(Path.GetFullPath(Path.Combine(user, name)), outputs);
                _mods = ModRuntime.StartAsync(root, user, options.GetValueOrDefault("mod-profile"),
                    options.ContainsKey("no-mods"), _error.WriteLine).GetAwaiter().GetResult();
                if (_mods.ContentRoot is { } composed)
                {
                    _player = new PlayerContentPaths(composed, _mods.Workspace);
                    if (package is not null)
                    {
                        string relative = Path.GetRelativePath(root!, package);
                        string resolved = relative == "." ? composed : PackageFiles.Resolve(composed, relative);
                        _package = ValidatePackageOutputs(resolved, outputs, _player);
                    }
                    root = composed;
                }
            }
            else LogicModHost.Initialize([], _error.WriteLine);

            if (options.TryGetValue("scenario-id", out var id))
            {
                var entry = ContentCatalogFiles.LoadAsync(root!, player: _player).GetAwaiter().GetResult().RequireScenario(id);
                _package = ValidatePackageOutputs(PackageFiles.Resolve(root!, entry.Package), outputs, _player);
            }
            return _mods is null ? null : ModEnvironment.Use(_mods.Identities);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        { throw new ContentException("Invalid mod or scenario configuration.", error); }
    }

    private static void ProtectDirectory(string root, Dictionary<string, string> outputs)
    {
        foreach (string path in outputs.Keys)
        {
            string relative = Path.GetRelativePath(root, path);
            if (!Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..")
                throw new UsageException($"Output would overwrite content or mod data: {path}");
        }
    }

    // Run before the report path is installed. Even a failed load must leave all inputs intact.
    private static (string Root, ScenarioContentManifest Manifest) ValidatePackageOutputs(string package,
        Dictionary<string, string> outputs, PlayerContentPaths? player = null)
    {
        void Protect(string path)
        {
            if (outputs.ContainsKey(path))
                throw new UsageException($"Output would overwrite a content input: {path}");
        }

        Protect(Path.Combine(package, "content.json"));
        try
        {
            var manifest = ScenarioContentFiles.ReadManifestAsync(package, player: player).GetAwaiter().GetResult();
            var root = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            foreach (string? relative in new[] { manifest.Scenario, manifest.Map, manifest.Definitions, manifest.OfficerDefaults,
                manifest.Geography, manifest.Locations, manifest.Text, manifest.SharedText, manifest.Illustrations, manifest.Presentation, manifest.SharedMessages })
                if (relative is not null) Protect(PackageFiles.Resolve(root, relative));
            foreach (string relative in manifest.Messages) Protect(PackageFiles.Resolve(root, relative));
            string map = PackageFiles.Resolve(root, manifest.Map);
            if (player is not null) map = player.ActivePath(map);
            if (PackageFiles.Exists(map))
            {
                var layout = PackageFiles.ReadAsync<ScenarioMapManifest>(map).GetAwaiter().GetResult();
                Protect(PackageFiles.Resolve(root, layout.Definition));
            }
            return (root, manifest);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException)
        { throw new ContentException("Invalid scenario content.", error); }
    }

    private static string Required(Dictionary<string, string> options, string key) => options.TryGetValue(key, out var value) ? value : throw new UsageException("Missing option: " + key);
    private static void Write(string path, byte[] bytes) => AtomicFile.Write(path, bytes);
    private sealed class UsageException(string message) : Exception(message);
    private sealed class ContentException(string message, Exception inner) : Exception(message, inner);
}

internal sealed class VerificationException(string message) : Exception(message);
