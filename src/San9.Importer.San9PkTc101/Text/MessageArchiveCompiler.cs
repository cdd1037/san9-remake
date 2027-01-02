using System.Security.Cryptography;
using System.Text.Json;
using San9.Content.Text;
using San9.Content.Packages;

namespace San9.Importer.San9PkTc101.Text;

public sealed record MessageRecordAudit(string Key, string Encoding, int Offset, int Length, int ConsumedBytes,
    bool FullyParsed, bool SemanticsConfirmed, bool ReferencesValid, bool DependenciesConfirmed, bool BindingFree, string[] RequiredBindings,
    string RawHex, MessageIssue[] Issues);
public sealed record MessageArchiveAudit(string File, string Sha256, string Encoding, string TrailerHex, MessageRecordAudit[] Records);

public static class MessageArchiveCompiler
{
    public static (Dictionary<string, MessageDefinition> Messages, MessageArchiveAudit Audit) Compile(byte[] bytes, string file, string catalog,
        OriginalMessagePresentation presentation = OriginalMessagePresentation.Standard, bool originalTextEdits = true)
    {
        var table = new San9MessageTable(bytes);
        Dictionary<string, MessageDefinition> messages = [];
        List<MessageRecordAudit> records = [];
        foreach (var (key, raw, encoding, offset, parsed) in ReadRecords(table, catalog, presentation, originalTextEdits))
        {
            messages.Add(key, parsed.Definition);
            records.Add(new(key, encoding, offset, raw.Length, parsed.ConsumedBytes,
                parsed.FullyParsed, parsed.SemanticsConfirmed, true, parsed.SemanticsConfirmed,
                false, [],
                Convert.ToHexString(raw), parsed.Issues));
        }
        var source = new Dictionary<string, MessageDefinition>(messages);
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            try { messages[record.Key] = OriginalMessageStyles.Compile(source[record.Key], source); }
            catch (InvalidDataException error)
            {
                messages[record.Key] = new([]);
                records[i] = record with { SemanticsConfirmed = false, DependenciesConfirmed = false,
                    Issues = [.. record.Issues, new(0, error.Message)] };
            }
        }
        var confirmed = records.Where(r => r.FullyParsed && r.SemanticsConfirmed)
            .ToDictionary(r => r.Key, r => source[r.Key]);
        for (int i = 0; i < records.Count; i++)
        {
            // Source dependencies remain authoritative even when style-bearing calls were expanded.
            var requirements = MessageGraph.Requirements(records[i].Key,source);
            records[i] = records[i] with { ReferencesValid = requirements.ReferencesValid, DependenciesConfirmed = MessageGraph.ReferencesValid(records[i].Key, confirmed),
                BindingFree = requirements.Bindings.Length == 0, RequiredBindings = requirements.Bindings };
        }
        return (messages, new(file, Convert.ToHexString(SHA256.HashData(bytes)), "cp950", table.TrailerHex, records.ToArray()));
    }

    public static (Dictionary<string, MessageDefinition> Messages, MessageContentAdaptation[] Adaptations) CompileForPublication(
        byte[] bytes, string file, string catalog, OriginalMessagePresentation? presentation = null,
        CancellationToken token = default, bool originalTextEdits = true, Action<string>? onInvalidDialogue = null)
    {
        var table = new San9MessageTable(bytes);
        bool direct = onInvalidDialogue is not null;
        var records = ReadRecords(table, catalog, presentation, originalTextEdits, allowPadding: direct);
        List<MessageContentAdaptation> adaptations = [];
        Dictionary<string, MessageDefinition> source = [];
        foreach (var (key, raw, _, _, parsed) in records)
        {
            token.ThrowIfCancellationRequested();
            source.Add(key, parsed.Definition);
            bool valid = parsed.FullyParsed && parsed.SemanticsConfirmed;
            if (valid && direct) continue;
            var adaptation = MessageContentPolicy.Apply(key, raw, catalog, source,
                presentation ?? OriginalMessagePresentation.Standard, originalTextEdits, requireReviewedTail: !direct);
            if (adaptation is not null) adaptations.Add(adaptation);
            if (valid || adaptation is not null) continue;
            string issue = $"Message {key} in {file} cannot be published: " +
                string.Join("; ", parsed.Issues.Select(issue => $"byte {issue.Offset}: {issue.Reason}"));
            if (onInvalidDialogue is null || !PublicationMessageCatalog.Groups.ContainsKey(key)) throw new InvalidDataException(issue);
            // A damaged dialogue must not execute a partially decoded branch.
            onInvalidDialogue(issue);
            source[key] = new([new MessageLiteral($"（文本 {key} 无法读取）")]);
        }
        // Apply all reviewed content decisions and validate source calls before expanding styles.
        foreach (string key in source.Keys)
            if (!MessageGraph.ReferencesValid(key, source))
                throw new InvalidDataException($"Invalid or cyclic message references: {key}.");
        Dictionary<string, MessageDefinition> messages = [];
        foreach (var (key, definition) in source)
        {
            token.ThrowIfCancellationRequested();
            try { messages.Add(key, OriginalMessageStyles.Compile(definition, source)); }
            catch (InvalidDataException error)
            { throw new InvalidDataException($"Message {key} style conversion failed: {error.Message}", error); }
        }
        MessageGraph.Validate(messages);
        return (messages, adaptations.ToArray());
    }

    private static IEnumerable<(string Key, byte[] Raw, string Encoding, int Offset, ParsedMessage Parsed)> ReadRecords(
        San9MessageTable table, string catalog, OriginalMessagePresentation? presentation, bool originalTextEdits, bool allowPadding = false)
    {
        var parser = new OriginalMessageParser(originalTextEdits);
        for (int i = 0; i < table.Count; i++)
        {
            var raw = table.Record(i);
            string key = $"{catalog}.{i}";
            // TC-101 retains twenty CP932 scenario placeholders, identified by exact byte signatures.
            bool japanese = i is >= 40 and <= 59 && (raw.AsSpan().SequenceEqual(Convert.FromHexString("92C789C1835683693F8349050505")) ||
                raw.AsSpan().SequenceEqual(Convert.FromHexString("92C789C183568369838A8349050505")));
            ParsedMessage parsed;
            if (japanese)
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                string value = MessageMarkup.Escape(System.Text.Encoding.GetEncoding(932, System.Text.EncoderFallback.ExceptionFallback,
                    System.Text.DecoderFallback.ExceptionFallback).GetString(raw.AsSpan(0, raw.Length - 3)));
                parsed = new(new([new MessageLiteral(value), new MessageReturn()]), raw.Length, true, []);
            }
            else
            {
                var recordPresentation = presentation ?? (PublicationMessageCatalog.SourceGroups.GetValueOrDefault(key) is "help" or "tutorial"
                    ? OriginalMessagePresentation.Help : OriginalMessagePresentation.Standard);
                parsed = parser.ParseSyntax(raw, catalog, presentation: recordPresentation, messageId: i);
                if (allowPadding && !parsed.FullyParsed)
                {
                    // Some editors pad the last field to its old length with extra terminator bytes.
                    int length = raw.AsSpan().TrimEnd((byte)5).Length + 3;
                    if (length < raw.Length)
                        parsed = parser.ParseSyntax(raw[..length], catalog, presentation: recordPresentation, messageId: i);
                }
            }
            yield return (key, raw, japanese ? "cp932" : "cp950", table.Offset(i), parsed);
        }
    }

    public static void Export(string dataDirectory, string output, Action<string>? progress = null, bool originalTextEdits = true)
    {
        Directory.CreateDirectory(output);
        foreach (var (file, catalog) in new[] { ("M_MsgPK.s9", "messages"), ("M_RtdnPK.s9", "biographies"), ("M_Msg.s9", "base-messages"), ("M_Rtdn.s9", "base-biographies") })
        {
            var (messages, audit) = Compile(File.ReadAllBytes(Path.Combine(dataDirectory, file)), file, catalog, originalTextEdits: originalTextEdits);
            File.WriteAllText(Path.Combine(output, catalog + ".json"), JsonSerializer.Serialize(messages, PackageFiles.JsonOptions), System.Text.Encoding.UTF8);
            File.WriteAllText(Path.Combine(output, catalog + "-audit.json"), JsonSerializer.Serialize(audit, PackageFiles.JsonOptions), System.Text.Encoding.UTF8);
            progress?.Invoke($"{file}: {audit.Records.Length} records; {audit.Records.Count(r => r.FullyParsed)} fully consumed; {audit.Records.Count(r => r.SemanticsConfirmed)} confirmed; {audit.Records.Count(r => r.BindingFree && r.DependenciesConfirmed)} binding-free.");
        }
    }
}
