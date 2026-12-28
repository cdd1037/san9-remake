using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace San9.Content.Mods;

/// <summary>Use one instance per ordered set of mods. A failed file does not publish writes.</summary>
public sealed partial class ModPatches
{
    private readonly List<string> _conflicts = [];
    private readonly Dictionary<string, Writes> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _names = [];
    public IReadOnlyList<string> Conflicts => _conflicts;

    public static int StableId(string name)
    {
        var parts = name.Split(':');
        if (parts.Length != 2 || parts.Any(p => p.Length is 0 or > 160 ||
            p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))))
            throw new InvalidDataException($"模组对象标识应采用 mod.id:local.name 格式：{name}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        return Authoring.CatalogIdentity.ModIdStart + (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % 2_000_000_000u);
    }

    public JsonNode Apply(string modId, string relativePath, JsonNode baseline, JsonArray operations,
        IReadOnlyDictionary<string, JsonElement>? settings = null)
    {
        var batch = new Batch(baseline.DeepClone(), _names, settings);
        for (int i = 0; i < operations.Count; i++)
        {
            try
            {
                batch.Execute(operations[i] as JsonObject ?? throw new InvalidDataException("操作必须是对象。"));
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or JsonException)
            {
                throw new InvalidDataException($"{modId} · {relativePath} · 第 {i + 1} 项：{ex.Message}", ex);
            }
        }
        try { UpdateCounters(batch.Result, baseline); }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{modId} · {relativePath} · 对象编号或下一编号无效。", ex);
        }
        if (!_files.TryGetValue(relativePath, out var file)) _files.Add(relativePath, file = new());
        var previousOwners = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in batch.Changes)
        {
            // Counters merge by maximum, so independent additions never overwrite each other.
            if (CounterPaths.Contains(path)) continue;
            previousOwners.Clear();
            file.Record(path, modId, previousOwners);
            foreach (string previous in previousOwners)
                if (previous != modId) _conflicts.Add($"{relativePath}{path}：{modId} 覆盖了 {previous} 的修改。");
        }
        foreach (var (id, name) in batch.NewNames) _names.Add(id, name);
        if (batch.Result is JsonObject root)
            foreach (var (kind, counter, rows) in Catalogs)
                if (root.ContainsKey(counter))
                    foreach (int added in Ids(root, rows).Except(Ids(baseline as JsonObject, rows)))
                        _origins[(relativePath, kind, added)] = modId;
        return batch.Result;
    }

    // A replacement invalidates earlier claims below that path. A subsequent field
    // write inherits the nearest ancestor owner until another mod replaces it.
    private sealed class Writes
    {
        private string? _owner;
        private readonly Dictionary<string, Writes> _children = new(StringComparer.Ordinal);

        public void Record(string path, string modId, HashSet<string> previous)
        {
            var node = this;
            foreach (string key in path.Split('/').Skip(1))
            {
                if (!node._children.TryGetValue(key, out var child))
                    node._children.Add(key, child = new() { _owner = node._owner });
                node = child;
            }
            node.Collect(previous);
            node._children.Clear();
            node._owner = modId;
        }

        private void Collect(HashSet<string> previous)
        {
            if (_owner is not null) previous.Add(_owner);
            foreach (var child in _children.Values) child.Collect(previous);
        }
    }

    private static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");
    // Each formation has at most one training rule and one grant per force. Their natural key
    // stays stable even when another author inserts a row ahead of it.
    private static string IdentityField(JsonArray? rows) =>
        rows?.Parent is JsonObject && rows.GetPropertyName() is "navalTraining" or "formationGrants" ? "formationId" : "id";
    private static string? RowKey(JsonNode? row, JsonArray? collection = null) =>
        row is JsonObject obj ? IdKey(obj[IdentityField(collection ?? row.Parent as JsonArray)]) : null;
    private static string? IdKey(JsonNode? id) => id?.GetValueKind() switch
    {
        JsonValueKind.String => "@=" + Escape(id.GetValue<string>()),
        JsonValueKind.Number when id.AsValue().TryGetValue<int>(out int number) && number >= 0
            => "@" + number.ToString(CultureInfo.InvariantCulture),
        JsonValueKind.Number when int.TryParse(id.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            => "@" + value.ToString(CultureInfo.InvariantCulture),
        _ => null
    };

    private sealed class Batch(JsonNode root, IReadOnlyDictionary<int, string> names, IReadOnlyDictionary<string, JsonElement>? settings)
    {
        // Commit only this file's new names, and only after all its operations succeed.
        public Dictionary<int, string> NewNames { get; } = [];
        public List<string> Changes { get; } = [];
        public JsonNode Result { get; private set; } = root;
        private readonly Dictionary<JsonArray, Dictionary<string, int>> _indexes = new(ReferenceEqualityComparer.Instance);

        // A bulk edit may touch every officer. Read the identity column once, and invalidate
        // positions on structural changes only. Row and field replacements cannot change a key.
        private Dictionary<string, int> Positions(JsonArray rows, string path)
        {
            if (_indexes.TryGetValue(rows, out var positions)) return positions;
            positions = new(rows.Count, StringComparer.Ordinal);
            string field = IdentityField(rows);
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] is JsonObject row && IdKey(row[field]) is string key && !positions.TryAdd(key, i))
                    throw new InvalidDataException($"对象编号重复：{path}（{key}）");
            _indexes.Add(rows, positions);
            return positions;
        }

        private int Resolve(string name)
        {
            int id = StableId(name);
            if (!names.TryGetValue(id, out var previous) && !NewNames.TryGetValue(id, out previous))
                NewNames.Add(id, name);
            else if (previous != name)
                throw new InvalidDataException($"模组标识冲突：{previous} 和 {name} 均映射到 {id}。");
            return id;
        }

        private int ArrayIndex(JsonArray rows, string key, string path)
        {
            int index;
            if (key.StartsWith('@'))
            {
                if (!key.StartsWith("@=", StringComparison.Ordinal) && key.Contains(':'))
                    key = "@" + Resolve(key[1..]).ToString(CultureInfo.InvariantCulture);
                index = Positions(rows, path).GetValueOrDefault(key, -1);
            }
            else if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index) ||
                index.ToString(CultureInfo.InvariantCulture) != key)
                throw new InvalidDataException($"数组路径无效：{path}");
            if ((uint)index >= rows.Count) throw new InvalidDataException($"找不到对象：{path}");
            return index;
        }

        private JsonNode? Expand(JsonNode? value)
        {
            if (value is JsonObject obj)
            {
                if (obj.Count == 1 && obj["$id"] is JsonValue id) return Resolve(id.GetValue<string>());
                if (obj.Count == 1 && obj.ContainsKey("$setting"))
                {
                    string key = Field(obj, "$setting");
                    if (settings is null || !settings.TryGetValue(key, out var setting))
                        throw new InvalidDataException($"未声明参数 {key}。");
                    return JsonValue.Create(setting);
                }
                var result = new JsonObject();
                foreach (var pair in obj) result.Add(pair.Key, Expand(pair.Value));
                return result;
            }
            if (value is JsonArray list)
            {
                var result = new JsonArray();
                foreach (var element in list) result.Add(Expand(element));
                return result;
            }
            return value?.DeepClone();
        }

        private static string Field(JsonObject operation, string key) =>
            operation[key]?.GetValue<string>() ?? throw new InvalidDataException($"缺少 {key}。");

        public void Execute(JsonObject operation)
        {
            string op = Field(operation, "op"), path = Field(operation, "path");
            if (operation.Any(p => p.Key is not ("op" or "path" or "value")) ||
                operation.ContainsKey("value") == (op == "remove"))
                throw new InvalidDataException($"操作字段无效：{op} {path}");
            if (path.Length > 0 && !path.StartsWith('/')) throw new InvalidDataException($"路径必须以 / 开头：{path}");
            string[] segments = path.Split('/');
            if (segments.Length > 65) throw new InvalidDataException($"补丁路径过深：{path}");
            JsonNode? parent = null, current = Result;
            string field = "", target = "";
            int index = -1;
            bool exists = true;
            foreach (string segment in segments.Skip(1))
            {
                parent = current;
                switch (parent)
                {
                    case JsonObject obj:
                        field = segment.Replace("~1", "/").Replace("~0", "~");
                        if (Escape(field) != segment) throw new InvalidDataException($"路径转义无效：{path}");
                        exists = obj.TryGetPropertyValue(field, out current);
                        target += "/" + segment;
                        break;
                    case JsonArray list:
                        index = ArrayIndex(list, segment, path);
                        current = list[index];
                        target += "/" + (RowKey(current) ?? segment);
                        exists = true;
                        break;
                    default:
                        throw new InvalidDataException($"不是对象或数组：{path}");
                }
            }
            if (!exists && op != "add") throw new InvalidDataException($"找不到字段：{path}");
            if (parent is JsonObject { Parent: JsonArray container } && field == IdentityField(container) && op is "remove" or "replace" or "add")
                throw new InvalidDataException($"不能更改对象编号：{path}");
            var value = Expand(operation["value"]);
            switch (op)
            {
                case "add" when !exists && parent is JsonObject obj:
                    obj.Add(field, value);
                    break;
                case "add" when current is JsonArray list && RowKey(value, list) is string key:
                    if (!Positions(list, path).TryAdd(key, list.Count))
                        throw new InvalidDataException($"新增对象编号重复：{path}/{key}");
                    list.Add(value);
                    target += "/" + key;
                    break;
                case "remove" when parent is JsonObject obj:
                    obj.Remove(field);
                    break;
                case "remove" when parent is JsonArray list:
                    list.RemoveAt(index);
                    _indexes.Remove(list);
                    break;
                case "replace":
                    if (JsonNode.DeepEquals(current, value)) return;
                    if (parent is JsonObject owner) owner[field] = value;
                    else if (parent is JsonArray array)
                    {
                        if (RowKey(current) != RowKey(value, array)) throw new InvalidDataException($"不能更改对象编号：{path}");
                        array[index] = value;
                    }
                    else Result = value ?? throw new InvalidDataException("不能将整个文件替换为 null。");
                    break;
                case "patch" when current is JsonObject obj && value is JsonObject patch:
                    Merge(target, obj, patch);
                    return;
                case "append" or "subtract" when current is JsonArray array:
                    foreach (var item in value is JsonArray values ? values : new JsonArray(value))
                        ChangeMember(target, array, item, op == "append");
                    return;
                case "reorder" when current is JsonArray rows && value is JsonArray order:
                    Reorder(rows, order, path);
                    _indexes.Remove(rows);
                    target += "/#order";
                    break;
                default:
                    throw new InvalidDataException($"操作或操作目标无效：{op} {path}");
            }
            Changes.Add(target);
        }

        private void Merge(string path, JsonObject current, JsonObject patch)
        {
            foreach (var (field, value) in patch)
            {
                string target = path + "/" + Escape(field);
                bool found = current.TryGetPropertyValue(field, out var original);
                if (found && JsonNode.DeepEquals(original, value)) continue;
                if (current.Parent is JsonArray rows && field == IdentityField(rows)) throw new InvalidDataException($"不能更改对象编号：{target}");
                if (original is JsonObject obj && value is JsonObject changes) Merge(target, obj, changes);
                else
                {
                    current[field] = value?.DeepClone();
                    Changes.Add(target);
                }
            }
        }

        private void ChangeMember(string path, JsonArray array, JsonNode? item, bool append)
        {
            int index = -1;
            string? key = RowKey(item, array);
            for (int i = 0; i < array.Count; i++)
                if (JsonNode.DeepEquals(array[i], item)) { index = i; break; }
                else if (key is not null && RowKey(array[i]) == key)
                    throw new InvalidDataException($"同一编号的对象内容不同：{path}/{key}");
            if (append == (index >= 0)) return;
            if (append) array.Add(item?.DeepClone());
            else array.RemoveAt(index);
            _indexes.Remove(array);
            Changes.Add(path + "/" + (key ?? "#" + Escape(item?.ToJsonString() ?? "null")));
        }

        private static void Reorder(JsonArray rows, JsonArray order, string path)
        {
            var indexed = rows.ToDictionary(row => RowKey(row) ?? IdKey(row) ??
                throw new InvalidDataException($"排序需要对象编号或标量身份：{path}"), StringComparer.Ordinal);
            var result = new List<JsonNode?>();
            foreach (var id in order)
            {
                if (IdKey(id) is not { } key || !indexed.Remove(key, out var row))
                    throw new InvalidDataException($"排序编号缺失或重复：{path}");
                result.Add(row);
            }
            result.AddRange(indexed.Values);
            rows.Clear();
            foreach (var item in result) rows.Add(item);
        }
    }
}
