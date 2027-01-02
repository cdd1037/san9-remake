using System.Security.Cryptography;
using San9.Content.Text;

namespace San9.Importer.San9PkTc101.Text;

public sealed record MessageContentAdaptation(string Key, string SourceSha256, string Decision, string DiscardedHex);

/// <summary>Reviewed remake content decisions; strict source decoding remains unchanged.</summary>
public static class MessageContentPolicy
{
    public static MessageContentAdaptation? Apply(string key, byte[] raw, string catalog,
        IDictionary<string, MessageDefinition> messages, OriginalMessagePresentation presentation = OriginalMessagePresentation.Standard,
        bool originalTextEdits = true, bool requireReviewedTail = true)
    {
        if (key is not ("messages.12629" or "messages.12630" or "messages.12631" or "messages.12712")) return null;
        if (!raw.AsSpan().EndsWith(new byte[] { 5, 5, 5, 1, (byte)'J' }))
        {
            if (!requireReviewedTail) return null;
            throw new InvalidDataException($"Message tail differs from the reviewed terminal-plus-incomplete-jump pattern: {key}.");
        }
        int messageId = int.Parse(key[(key.LastIndexOf('.') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var parsed = new OriginalMessageParser(originalTextEdits).ParseSyntax(raw[..^2], catalog, presentation: presentation, messageId: messageId);
        if (!parsed.FullyParsed || !parsed.SemanticsConfirmed)
            throw new InvalidDataException($"Message has an unsupported body before its reviewed tail: {key}.");
        messages[key] = parsed.Definition;
        return new(key, Convert.ToHexString(SHA256.HashData(raw)),
            "End at the complete terminal delimiter; discard the trailing jump without a target, preserving body and branches.", "014A");
    }
}
