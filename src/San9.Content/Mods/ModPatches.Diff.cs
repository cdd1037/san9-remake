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
            if (op != "remove") entry.Add("value", value);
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
            var oldItems = Index(oldArray, row => RowKey(row));
            var newItems = Index(newArray, row => RowKey(row));
            if (oldItems is not null && newItems is not null)
            {
                foreach (string key in oldItems.Keys)
                    if (!newItems.ContainsKey(key)) Emit("remove", path + "/" + key);
                foreach (var (key, row) in newItems)
                    if (oldItems.TryGetValue(key, out var old)) Compare(path + "/" + key, old, row, operations);
                    else Emit("add", path, row.DeepClone());
                if (NeedsReorder(oldItems, newItems))
                    Emit("reorder", path, new JsonArray(newItems.Values.Select(r => r[IdentityField(newArray)]!.DeepClone()).ToArray()));
                return;
            }
            // Changes to a set of identities must not erase entries added by a different mod.
            if (IsSet(path) && Index(oldArray, IdKey) is { } oldSet && Index(newArray, IdKey) is { } newSet)
            {
                EmitMembers("subtract", oldSet, newSet);
                EmitMembers("append", newSet, oldSet);
                if (NeedsReorder(oldSet, newSet)) Emit("reorder", path, newArray.DeepClone());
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
        Emit("replace", path, after?.DeepClone());

        void EmitMembers(string op, Dictionary<string, JsonNode> source, Dictionary<string, JsonNode> other)
        {
            var members = new JsonArray();
            foreach (var (key, value) in source)
                if (!other.ContainsKey(key)) members.Add(value.DeepClone());
            if (members.Count > 0) Emit(op, path, members);
        }
    }

    // Removals preserve the old order. New members are appended in target order.
    private static bool NeedsReorder(Dictionary<string, JsonNode> before, Dictionary<string, JsonNode> after) =>
        !before.Keys.Where(after.ContainsKey).Union(after.Keys).SequenceEqual(after.Keys);

    private static Dictionary<string, JsonNode>? Index(JsonArray rows, Func<JsonNode, string?> identify)
    {
        var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row is null || identify(row) is not string key || !result.TryAdd(key, row)) return null;
        return result;
    }

    private static bool IsSet(string path)
    {
        if (path.EndsWith("/value", StringComparison.Ordinal)) path = path[..^6];
        return path[(path.LastIndexOf('/') + 1)..] is "learnedTactics" or "providedTactics" or "masteredCategories"
            or "compatibleFormations" or "enabledTacticIds" or "favoredOwnerIds" or "navalPriority"
            or "learnedTacticIds" or "automaticTactics" or "siegeTowerFormationIds";
    }
}
