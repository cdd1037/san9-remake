using System.Globalization;
using System.Text;

namespace San9.Application.Authoring;

public sealed record TableChange(int Line, int Id, string Name, string Difference)
{
    public int Number { get; init; } = Id;
}

public sealed class TablePreview
{
    private readonly Action _apply;
    internal TablePreview(IReadOnlyList<TableChange> rows, Action apply) => (Rows, _apply) = (rows, apply);
    public IReadOnlyList<TableChange> Rows { get; }
    public void Apply() => _apply();
}

public sealed class BatchTable
{
    private readonly Func<string, TablePreview> _preview;
    internal BatchTable(string template, Func<string, TablePreview> preview) => (Template, _preview) = (template, preview);
    public string Template { get; }
    public TablePreview Preview(string text) => _preview(text);
}

internal sealed partial class EditorBatch<T>
{
    private sealed record Column(string Label, Func<T, long> Read, Func<T, long, T> Write, Func<T, long> Limit);
    private readonly List<Column> _columns = [];

    // Keep the display name as one inert spreadsheet cell. Only integer fields are writable.
    private static string DisplayName(string value)
    {
        string name = value.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        return name.Length > 0 && name[0] is '=' or '+' or '-' or '@' or '\'' or '"' ? "'" + name : name;
    }

    private BatchTable CreateTable(IEnumerable<int> selected)
    {
        RequireCurrent();
        var ids = selected.ToHashSet();
        if (ids.Count == 0) throw new InvalidDataException("请先选择要编辑的对象。");
        var rows = _items.Where(row => ids.Contains(row.Id)).ToDictionary(row => Number(row.Id));
        if (rows.Count != ids.Count) throw new InvalidDataException("选择中包含不存在的编号。");
        var template = new StringBuilder("ID\t名称");
        foreach (var column in _columns) template.Append('\t').Append(column.Label);
        foreach (var row in rows.Values)
        {
            template.Append('\n').Append(Number(row.Id)).Append('\t').Append(DisplayName(row.Name));
            foreach (var column in _columns) template.Append('\t').Append(column.Read(row.Value));
        }
        return new(template.ToString(), Preview);

        TablePreview Preview(string text)
        {
            RequireCurrent();
            string[] lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
            string[] header = lines[0].Split('\t', StringSplitOptions.TrimEntries);
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < header.Length; i++)
            {
                string key = header[i];
                if (!key.Equals("ID", StringComparison.OrdinalIgnoreCase) && key != "名称" && !_columns.Any(c => c.Label == key))
                    throw new InvalidDataException($"表头第 {i + 1} 列「{key}」无法识别。请保留表头，列之间使用制表符。");
                if (!positions.TryAdd(key, i)) throw new InvalidDataException($"表头重复列「{key}」。");
            }
            if (!positions.TryGetValue("ID", out int identity)) throw new InvalidDataException("请保留 ID 列。");
            // Always apply dependent fields in schema order, even when the author sorts columns.
            var columns = _columns.Where(c => positions.ContainsKey(c.Label)).ToArray();
            if (columns.Length == 0) throw new InvalidDataException("请至少保留一个数值列。");
            var seen = new HashSet<int>();
            var changes = new Dictionary<int, T>();
            var differences = new List<TableChange>();
            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                string[] cells = lines[i].Split('\t', StringSplitOptions.TrimEntries);
                int line = i + 1;
                if (cells.Length != header.Length)
                    throw new InvalidDataException($"第 {line} 行有 {cells.Length} 列，表头有 {header.Length} 列。");
                if (!int.TryParse(cells[identity], NumberStyles.None, CultureInfo.InvariantCulture, out int id) || !rows.TryGetValue(id, out var row))
                    throw new InvalidDataException($"第 {line} 行的 ID「{cells[identity]}」不在已选范围内。");
                if (!seen.Add(id)) throw new InvalidDataException($"第 {line} 行的 ID {id} 重复。");
                if (positions.TryGetValue("名称", out int nameIndex) && cells[nameIndex] is { Length: > 0 } name &&
                    name != DisplayName(row.Name) && name != DisplayName(row.Name).TrimStart('\''))
                    throw new InvalidDataException($"第 {line} 行的名称与 ID {id} 不符，应为「{row.Name}」。");

                var next = row.Value;
                foreach (var column in columns)
                {
                    string cell = cells[positions[column.Label]];
                    if (cell.Length == 0) continue;
                    long limit = column.Limit(next);
                    if (!long.TryParse(cell, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value > limit)
                        throw new InvalidDataException($"第 {line} 行「{row.Name}」的{column.Label}须为 0 至 {limit} 的整数。");
                    if (column.Read(next) != value) next = column.Write(next, value);
                }
                if (ReferenceEquals(next, row.Value)) continue;
                string difference = string.Join("　", _columns.Where(c => c.Read(row.Value) != c.Read(next))
                    .Select(c => $"{c.Label} {c.Read(row.Value)} → {c.Read(next)}"));
                if (difference.Length == 0) continue;
                changes.Add(row.Id, next);
                differences.Add(new(line, row.Id, row.Name, difference) { Number = id });
            }
            return new(differences.AsReadOnly(), () => Commit(changes));
        }
    }
}
