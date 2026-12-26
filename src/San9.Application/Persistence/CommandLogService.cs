using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Application.AI;
using San9.Core.Simulation;

namespace San9.Application.Persistence;

public sealed record CommandLogHeader(int FormatVersion, string RulesVersion, ulong Seed, string ScenarioId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableList<ModIdentity>? Mods { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public string ContentSetId { get; init; } = San9.Content.Scenarios.ScenarioInitialState.OriginalContentSetId;
    [System.Text.Json.Serialization.JsonRequired] public San9.Content.Scenarios.SessionDefinitions Definitions { get; init; } = San9.Content.Scenarios.SessionDefinitions.Empty;
    [System.Text.Json.Serialization.JsonRequired] public San9.Core.Domain.NewGameSettings NewGame { get; init; } = new();
    [System.Text.Json.Serialization.JsonRequired] public San9.Core.Domain.CompanionSettings Companion { get; init; } = San9.Core.Domain.CompanionSettings.Default;
    [System.Text.Json.Serialization.JsonRequired] public ImmutableArray<int> PlayerForceIds { get; init; } = [];
    [System.Text.Json.Serialization.JsonRequired] public int ComputerDamageBonusPercent { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public bool BattleDeathsEnabled { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public ControllerKind PlayerForceController { get; init; } = ControllerKind.Player;
    [System.Text.Json.Serialization.JsonRequired, System.Text.Json.Serialization.JsonPropertyName("originalAi")] public San9.Content.Scenarios.AiDefinition AiPolicy { get; init; } = San9.Content.Scenarios.AiDefinition.Default;
}
public sealed record ReplayAttempt(int Line, SessionRequest? Request, SessionDisposition Disposition, SessionRejection Rejection);
public sealed record ReplayResult(int Accepted, int AlreadyProcessed, ReplayAttempt? FirstFailure,
    ImmutableArray<DomainEvent> Events, ImmutableArray<ReplayAttempt> Attempts);

public sealed class CommandLogException(int line, string message, Exception? inner = null) : Exception(message, inner)
{
    public int Line { get; } = line;
}

public static class CommandLogService
{
    /// <summary>Describes the input script's starting configuration; the caller owns its explicit requests.</summary>
    public static CommandLogHeader CreateHeader(GameSession session)
    {
        var simulation = session.Snapshot.Simulation;
        return new(SessionProtocol.LogFormatVersion, SessionProtocol.RulesVersion, simulation.InitialSeed, session.ScenarioId)
            { Mods = session.SavedMods, ContentSetId = session.ContentSetId, Definitions = session.Definitions, NewGame = simulation.NewGame, Companion = session.Companion, PlayerForceIds = session.InitialPlayerForceIds, BattleDeathsEnabled = simulation.BattleDeathsEnabled,
                ComputerDamageBonusPercent = simulation.ComputerDamageBonusPercent,
                PlayerForceController = session.PlayerForceController, AiPolicy = session.Ai.Policy };
    }

    public static void Write(string path, CommandLogHeader header, IEnumerable<SessionRequest> requests)
        => AtomicFile.WriteLines(path, requests.Select(request => CanonicalJson.Encode(request)).Prepend(CanonicalJson.Encode(header)));

    // Decode only one record at a time. A bad byte in a later line must not invalidate an accepted prefix.
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static IEnumerable<ReadOnlyMemory<byte>> Records(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[16384];
        var line = new ArrayBufferWriter<byte>();
        int count;
        while ((count = file.Read(buffer)) != 0)
        {
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                if (end < 0) { line.Write(buffer.AsSpan(start, count - start)); break; }
                line.Write(buffer.AsSpan(start, end - start));
                yield return line.WrittenMemory;
                line.ResetWrittenCount();
                start = end + 1;
            }
        }
        if (line.WrittenCount > 0) yield return line.WrittenMemory;
    }

    public static CommandLogHeader ReadHeader(string path)
    {
        using var reader = Records(path).GetEnumerator();
        return ReadHeader(reader, ModEnvironment.Current);
    }

    private static CommandLogHeader ReadHeader(IEnumerator<ReadOnlyMemory<byte>> reader, ImmutableList<ModIdentity> mods)
    {
        if (!reader.MoveNext()) throw new CommandLogException(1, "Missing log header.");
        var bytes = reader.Current;
        if (bytes.Span.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        var header = Parse<CommandLogHeader>(bytes, 1);
        if (header.FormatVersion != SessionProtocol.LogFormatVersion || string.IsNullOrWhiteSpace(header.RulesVersion) ||
            string.IsNullOrWhiteSpace(header.ScenarioId) || string.IsNullOrWhiteSpace(header.ContentSetId))
            throw new CommandLogException(1, "Invalid log version or scenario identity.");
        if (ModEnvironment.Mismatch(header.Mods, mods) is { } mismatch)
            throw new CommandLogException(1, mismatch);
        if (header.Definitions is null || header.NewGame is null || header.Companion is null || header.PlayerForceIds.IsDefault || header.PlayerForceIds.Any(id => id < 0) ||
            header.PlayerForceIds.Distinct().Count() != header.PlayerForceIds.Length) throw new CommandLogException(1, "Invalid new-game configuration.");
        try { header.Definitions.Validate(); header.NewGame.Validate(); header.Companion.Validate(); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException) { throw new CommandLogException(1, "Invalid new-game settings.", error); }
        if (!Enum.IsDefined(header.PlayerForceController) || header.AiPolicy is null)
            throw new CommandLogException(1, "Invalid player force controller.");
        return header;
    }

    /// <summary>Stream events instead of retaining them when requested. Only newly accepted operations publish work.</summary>
    public static ReplayResult Replay(string path, GameSession session, Action<DomainEvent>? consumeEvent = null,
        Action<AiWorkReport>? consumeWork = null)
    {
        using var reader = Records(path).GetEnumerator();
        var header = ReadHeader(reader, session.Mods);
        if (header.ContentSetId != session.ContentSetId || header.ScenarioId != session.ScenarioId ||
            header.ComputerDamageBonusPercent != session.Snapshot.Simulation.ComputerDamageBonusPercent ||
            header.Seed != session.Snapshot.Simulation.InitialSeed ||
            // PK operations may have changed this setting since the script started.
            (session.NextOperationSequence == 0 && header.BattleDeathsEnabled != session.Snapshot.Simulation.BattleDeathsEnabled) ||
            header.PlayerForceController != session.PlayerForceController || header.NewGame != session.Snapshot.Simulation.NewGame ||
            header.Companion != session.Companion || CanonicalJson.Text(header.Definitions) != CanonicalJson.Text(session.Definitions) ||
            !header.PlayerForceIds.SequenceEqual(session.InitialPlayerForceIds) ||
            CanonicalJson.Text(header.AiPolicy) != CanonicalJson.Text(session.Ai.Policy))
            throw new CommandLogException(1, "Log version, seed or session configuration mismatch.");
        session.ReportRulesVersion(header.RulesVersion);
        int line = 1, accepted = 0, alreadyProcessed = 0;
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var attempts = ImmutableArray.CreateBuilder<ReplayAttempt>();
        while (reader.MoveNext())
        {
            line++;
            SessionRequest request;
            try { request = Parse<SessionRequest>(reader.Current, line); }
            catch (CommandLogException)
            {
                var invalid = new ReplayAttempt(line, null, SessionDisposition.Rejected, SessionRejection.InvalidRequest);
                attempts.Add(invalid);
                return new(accepted, alreadyProcessed, invalid, events.ToImmutable(), attempts.ToImmutable());
            }
            var result = session.Apply(request);
            var attempt = new ReplayAttempt(line, request, result.Disposition, result.Rejection);
            attempts.Add(attempt);
            if (result.Disposition == SessionDisposition.Rejected)
                return new(accepted, alreadyProcessed, attempt, events.ToImmutable(), attempts.ToImmutable());
            if (result.Disposition == SessionDisposition.AlreadyProcessed) alreadyProcessed++;
            else
            {
                accepted++;
                if (consumeWork is not null)
                    foreach (var work in session.LastAiWork) consumeWork(work);
            }
            if (consumeEvent is null) events.AddRange(result.Events);
            else foreach (var entry in result.Events) consumeEvent(entry);
        }
        return new(accepted, alreadyProcessed, null, events.ToImmutable(), attempts.ToImmutable());
    }

    private static T Parse<T>(ReadOnlyMemory<byte> bytes, int line)
    {
        try
        {
            _ = Utf8.GetCharCount(bytes.Span);
            return StrictJson.Deserialize<T>(bytes);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        { throw new CommandLogException(line, "Invalid log record.", error); }
    }
}
