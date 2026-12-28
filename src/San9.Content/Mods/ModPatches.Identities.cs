using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Authoring;

namespace San9.Content.Mods;

public sealed partial class ModPatches
{
    private static readonly (string Kind, string Counter, string Rows)[] Catalogs =
    [
        ("officer", "nextOfficerId", "officers"), ("formation", "nextFormationId", "formations"),
        ("tactic", "nextTacticId", "tactics"), ("rank", "nextRankId", "ranks"),
        ("office", "nextOfficeId", "offices"), ("treasure", "nextTreasureId", "treasures")
    ];

    private readonly ConcurrentDictionary<(string Path, string Kind, int Id), string> _origins = new();
    internal string? Origin(string path, string kind, int id) => _origins.GetValueOrDefault((path, kind, id));

    private static readonly HashSet<string> CounterPaths = Catalogs.Select(c => "/" + c.Counter).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<int> Ids(JsonObject? document, string rows)
    {
        if (document is null) yield break;
        foreach (var source in new[] { document, document["information"] as JsonObject, document["military"] as JsonObject })
            if (source?[rows] is JsonArray items)
                foreach (var row in items.OfType<JsonObject>())
                    if (row["id"]?.Deserialize<int>() is int id) yield return id;
    }

    // Only local identities advance the author's allocation counters.
    private static void UpdateCounters(JsonNode document, JsonNode? baseline)
    {
        if (document is not JsonObject root) return;
        foreach (var (_, counter, rows) in Catalogs)
        {
            if (root[counter] is not { } current) continue;
            long next = (long)CatalogIdentity.LocalMaximum(Ids(root, rows)) + 1;
            if (baseline is JsonObject original && original[counter] is { } old)
                next = Math.Max(next, old.Deserialize<long>());
            long value = current.Deserialize<long>();
            if (value < next || value > CatalogIdentity.ModIdStart && next <= CatalogIdentity.ModIdStart) root[counter] = next;
        }
    }

    /// <summary>Export the whole group together: an officer and its references can live in different files.</summary>
    public static Dictionary<string, JsonNode> NamespaceNewIds(string modId,
        IReadOnlyDictionary<string, JsonNode> before, IReadOnlyDictionary<string, JsonNode> after,
        IReadOnlyDictionary<string, string>? imageKeys = null)
    {
        var copies = after.ToDictionary(p => p.Key, p => p.Value.DeepClone(), StringComparer.Ordinal);
        RemapNewIds(modId, before, copies, imageKeys);
        return copies;
    }

    // The publisher owns its freshly read documents, so it can rewrite them in place.
    internal static void RemapNewIds(string modId, IReadOnlyDictionary<string, JsonNode> before,
        IReadOnlyDictionary<string, JsonNode> after, IReadOnlyDictionary<string, string>? imageKeys)
    {
        var remap = new Dictionary<(string Kind, int Id), int>();
        var claimed = new Dictionary<int, string>();
        foreach (var (path, doc) in after)
        {
            if (doc is not JsonObject changed || !before.TryGetValue(path, out var baseline) ||
                baseline is not JsonObject original) continue;
            foreach (var (kind, counter, rows) in Catalogs)
            {
                if (!original.ContainsKey(counter) || !changed.ContainsKey(counter)) continue;
                var occupied = Ids(original, rows).ToHashSet();
                foreach (int number in Ids(changed, rows).Except(occupied))
                {
                    string name = $"{modId}:{kind}.{number.ToString(CultureInfo.InvariantCulture)}";
                    int id = StableId(name);
                    if (occupied.Contains(id) || claimed.TryGetValue(id, out var previous) && previous != name)
                        throw new InvalidDataException($"导出对象 {name} 的编号 {id} 发生冲突。");
                    claimed[id] = name;
                    remap[(kind, number)] = id;
                }
            }
        }
        foreach (var (path, doc) in after)
        {
            if (doc is not JsonObject root ||
                !root.ContainsKey("scenarioId") && !Catalogs.Any(c => root.ContainsKey(c.Counter))) continue;
            if (remap.Count > 0 || imageKeys?.Count > 0) Rewrite(root, "", "", remap, imageKeys);
            // A publishing workspace's allocation history belongs to that profile only.
            var baseline = before.GetValueOrDefault(path);
            if (baseline is JsonObject original)
                foreach (var (_, counter, _) in Catalogs)
                    if (original[counter] is { } prior && root.ContainsKey(counter))
                        root[counter] = prior.DeepClone();
            UpdateCounters(root, baseline);
        }
    }

    private static string? ReferenceKind(string parent, string field)
    {
        if (field == "id") return parent switch
        {
            "officers" or "additionalOfficerDefaults" => "officer",
            "treasures" or "treasureStates" => "treasure",
            "offices" => "office", "ranks" => "rank", "tactics" => "tactic", "formations" => "formation",
            _ => null
        };
        if (field is "firstId" or "secondId") return parent switch
        {
            "domesticPairs" or "pairs" => "officer",
            "linkBonusExchange" or "snipingBonusExchange" => "formation",
            _ => null
        };
        if (field.StartsWith("next", StringComparison.Ordinal)) return null;
        if (field is "learnedTactics" or "providedTactics" or "automaticTactics" or "tacticPriority"
            or "automaticTacticLearningId" or "captureTacticLearningId") return "tactic";
        if (field is "compatibleFormations" or "navalPriority") return "formation";
        if (field == "imperialSealId") return "treasure";
        if (field is "parentId" or "adviserId" or "commanderId" or "favoredOwnerIds" or "successionOrder" or
            "brideId" or "emperorId" or "patronId" or "opponentId" or "opponentIds" or "recruitId" or "successorId"
            or "instigatorId" or "supporterIds" or "companionId" or "companionIds" or "recommenderId") return "officer";
        int suffix = field.EndsWith("Id", StringComparison.Ordinal) ? 2 : field.EndsWith("Ids", StringComparison.Ordinal) ? 3 : 0;
        if (suffix == 0) return null;
        foreach (string kind in ReferenceSuffixes)
            if (field.AsSpan(0, field.Length - suffix).EndsWith(kind, StringComparison.OrdinalIgnoreCase))
                return kind is "leader" or "ruler" or "bloodline" ? "officer" : kind;
        return null;
    }

    private static readonly string[] ReferenceSuffixes =
        ["officer", "leader", "ruler", "bloodline", "rank", "office", "tactic", "formation", "treasure"];

    private static void Rewrite(JsonNode node, string parent, string field, Dictionary<(string, int), int> remap,
        IReadOnlyDictionary<string, string>? imageKeys)
    {
        if (node is JsonObject row)
        {
            // Overrides wrap a value without changing the meaning of its field.
            if (row.Count == 1 && row["value"] is { } wrapped)
            {
                Rewrite(wrapped, parent, field, remap, imageKeys);
                return;
            }
            if (field == "memberPositions")
            {
                foreach (var (key, value) in row.ToArray())
                    if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int old) &&
                        remap.TryGetValue(("officer", old), out int id))
                    {
                        row.Remove(key);
                        row.Add(id.ToString(CultureInfo.InvariantCulture), value);
                    }
                return;
            }
            foreach (var (key, value) in row.ToArray())
                if (value is not null)
                    Rewrite(value, field, field == "formations" && parent == "military" && row["id"] is null
                        ? "formationId" : key, remap, imageKeys);
            if (remap.Count > 0 && field == "pairs" && row["firstId"] is { } first && row["secondId"] is { } second &&
                first.GetValue<int>() > second.GetValue<int>())
            {
                row["firstId"] = second.DeepClone();
                row["secondId"] = first.DeepClone();
            }
            return;
        }
        if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
                if (array[i] is { } item) Rewrite(item, parent, field, remap, imageKeys);
            return;
        }
        if (node is not JsonValue scalar) return;
        if (field is "imageKey" or "patternKey" && imageKeys is not null &&
            scalar.TryGetValue<string>(out var imageKey) && imageKeys.TryGetValue(imageKey, out string? published))
        {
            scalar.ReplaceWith(published);
            return;
        }
        if (field is "nameKey" or "biographyKey" or "courtesyNameKey" &&
            scalar.TryGetValue<string>(out var text) && text.StartsWith("authored.officer.", StringComparison.Ordinal))
        {
            var parts = text.Split('.');
            if (int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int old) &&
                remap.TryGetValue(("officer", old), out int updated))
            {
                parts[2] = updated.ToString(CultureInfo.InvariantCulture);
                scalar.ReplaceWith(string.Join('.', parts));
            }
        }
        if (scalar.TryGetValue<int>(out int number) && ReferenceKind(parent, field) is { } kind &&
            remap.TryGetValue((kind, number), out int replacement)) scalar.ReplaceWith(replacement);
    }
}
