using System.Globalization;
using System.Text.Json.Nodes;

namespace San9.Content.Mods;

public sealed partial class ModPatches
{
    /// <summary>Build a new document from an existing one without overwriting the source.</summary>
    public static JsonObject Variant(string from, JsonNode source, JsonNode target) =>
        new() { ["from"] = ModLibrary.JsonPath(from), ["operations"] = Diff(source, target) };

    public static JsonArray Diff(JsonNode before, JsonNode after)
    {
        var operations = new JsonArray();
        Compare("", before, after, operations);
        return operations;
    }

    private static void Compare(string path, JsonNode? before, JsonNode? after, JsonArray operations)
    {
        if (JsonNode.DeepEquals(before, after)) return;
        void Emit(string op, string at, JsonNode? value = null)
        {
            var entry = new JsonObject { ["op"] = op, ["path"] = at };
            if (op != "remove") entry.Add("value", value?.DeepClone());
            operations.Add(entry);
        }
        if (before is JsonObject oldRow && after is JsonObject newRow)
        {
            var patch = new JsonObject();
            foreach (var (key, _) in oldRow)
                if (!newRow.ContainsKey(key)) Emit("remove", path + "/" + Escape(key));
            foreach (var (key, value) in newRow)
            {
                string at = path + "/" + Escape(key);
                if (oldRow.TryGetPropertyValue(key, out var oldValue))
                {
                    if (value is JsonArray && oldValue is JsonArray || value is JsonObject && oldValue is JsonObject)
                    {
                        Compare(at, oldValue, value, operations);
                        continue;
                    }
                    if (JsonNode.DeepEquals(oldValue, value)) continue;
                }
                patch[key] = value?.DeepClone();
            }
            if (patch.Count > 0) Emit("patch", path, patch);
            return;
        }
        if (before is JsonArray oldArray && after is JsonArray newArray)
        {
            var oldItems = Index(oldArray);
            var newItems = Index(newArray);
            if (oldItems is not null && newItems is not null)
            {
                foreach (string key in oldItems.Keys)
                    if (!newItems.ContainsKey(key)) Emit("remove", path + "/" + key);
                foreach (var (key, row) in newItems)
                    if (oldItems.TryGetValue(key, out var old)) Compare(path + "/" + key, old, row, operations);
                    else Emit("add", path, row);
                if (!oldItems.Keys.Where(newItems.ContainsKey).Union(newItems.Keys).SequenceEqual(newItems.Keys))
                    Emit("reorder", path, new JsonArray(newItems.Values.Select(r => r[IdentityField(newArray)]!.DeepClone()).ToArray()));
                return;
            }
            // Changes to a set of identities must not erase entries added by a different mod.
            if (IsSet(path) && ScalarSet(oldArray) is { } oldSet && ScalarSet(newArray) is { } newSet)
            {
                if (oldSet.Keys.Except(newSet.Keys).Any())
                    Emit("subtract", path, new JsonArray(oldSet.Where(p => !newSet.ContainsKey(p.Key))
                        .Select(p => p.Value.DeepClone()).ToArray()));
                if (newSet.Keys.Except(oldSet.Keys).Any())
                    Emit("append", path, new JsonArray(newSet.Where(p => !oldSet.ContainsKey(p.Key))
                        .Select(p => p.Value.DeepClone()).ToArray()));
                if (!oldSet.Keys.Where(newSet.ContainsKey).Union(newSet.Keys).SequenceEqual(newSet.Keys))
                    Emit("reorder", path, newArray);
                return;
            }
            // Positional arrays such as terrain cells can be large. Keep individual changes local.
            if (oldArray.Count == newArray.Count && oldArray.All(r => RowKey(r) is null) &&
                newArray.All(r => RowKey(r) is null))
            {
                for (int i = 0; i < oldArray.Count; i++)
                    Compare(path + "/" + i.ToString(CultureInfo.InvariantCulture), oldArray[i], newArray[i], operations);
                return;
            }
        }
        Emit("replace", path, after);
    }

    private static Dictionary<string, JsonObject>? Index(JsonArray rows)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row is not JsonObject obj || RowKey(row) is not string key || !result.TryAdd(key, obj))
                return null;
        return result;
    }

    private static bool IsSet(string path)
    {
        if (path.EndsWith("/value", StringComparison.Ordinal)) path = path[..^6];
        return path[(path.LastIndexOf('/') + 1)..] is "learnedTactics" or "providedTactics" or "masteredCategories"
            or "compatibleFormations" or "enabledTacticIds" or "favoredOwnerIds" or "navalPriority"
            or "learnedTacticIds" or "automaticTactics" or "siegeTowerFormationIds";
    }

    private static Dictionary<string, JsonNode>? ScalarSet(JsonArray rows)
    {
        var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row is null || IdKey(row) is not string key || !result.TryAdd(key, row)) return null;
        return result;
    }
}
