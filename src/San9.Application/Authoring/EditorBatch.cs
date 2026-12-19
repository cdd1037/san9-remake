namespace San9.Application.Authoring;

public enum BatchOperation { Set, Add, Percent, Fill }

public sealed record BatchRow(int Id, string Name, string Context, string Before, string After, string Note, bool Invalid)
{
    public int Number { get; init; } = Id;
    public bool Changed => !Invalid && Before != After;
}

public sealed class BatchPreview
{
    private readonly Action<IEnumerable<int>> _apply;
    internal BatchPreview(IReadOnlyList<BatchRow> rows, Action<IEnumerable<int>> apply) => (Rows, _apply) = (rows, apply);
    public IReadOnlyList<BatchRow> Rows { get; }
    public void Apply(IEnumerable<int> selected) => _apply(selected);
}

public sealed class BatchField
{
    private readonly Func<BatchOperation, long, BatchPreview> _preview;
    public string Name { get; }
    public bool IsToggle { get; }
    public bool CanFill { get; }
    private readonly Func<IEnumerable<int>, BatchTable>? _table;
    internal BatchField(string name, bool toggle, bool fill, Func<BatchOperation, long, BatchPreview> preview,
        Func<IEnumerable<int>, BatchTable>? table) =>
        (Name, IsToggle, CanFill, _preview, _table) = (name, toggle, fill, preview, table);
    public BatchPreview Preview(BatchOperation operation, long operand) => _preview(operation, operand);
    public BatchTable Table(IEnumerable<int> selected) =>
        _table?.Invoke(selected) ?? throw new InvalidDataException("表格编辑仅支持数值字段。");
}

/// <summary>The displayed rows and the candidate applied on confirmation come from the same draft revision.</summary>
internal sealed partial class EditorBatch<T>(IEditorHistory history, IEnumerable<T> source, Func<T, int> identity,
    Func<T, string> name, Func<T, string> context, Action<IReadOnlyDictionary<int, T>> apply, Func<int, int>? displayNumber = null) where T : class
{
    private int Number(int id) => displayNumber?.Invoke(id) ?? id;
    private readonly long _revision = history.Revision;
    private readonly (T Value, int Id, string Name, string Context)[] _items =
        source.Select(row => (row, identity(row), name(row), context(row))).ToArray();
    private readonly List<BatchField> _fields = [];
    public IReadOnlyList<BatchField> Fields => _fields;

    public void Add(string label, Func<T, long> read, Func<T, long, T> write, long maximum = int.MaxValue,
        Func<T, long>? limit = null, Func<T, T, string>? note = null, bool toggle = false)
    {
        if (!toggle) _columns.Add(new(label, read, write, limit ?? (_ => maximum)));
        _fields.Add(new(label, toggle, limit is not null, Preview, toggle ? null : CreateTable));
        string Format(long value) => toggle ? (value == 0 ? "未学" : "已学") : value.ToString();
        BatchPreview Preview(BatchOperation operation, long operand)
        {
            if (toggle && (operation != BatchOperation.Set || operand is < 0 or > 1) ||
                operation == BatchOperation.Fill && limit is null || !Enum.IsDefined(operation))
                throw new InvalidDataException("该字段不支持指定操作。");
            var rows = new List<BatchRow>(_items.Length);
            var changes = new Dictionary<int, T>();
            foreach (var (item, id, title, detail) in _items)
            {
                long before = read(item);
                long cap = limit?.Invoke(item) ?? maximum;
                decimal after = operation switch
                {
                    BatchOperation.Add => before + (decimal)operand,
                    BatchOperation.Percent => decimal.Round(before * (decimal)operand / 100, 0, MidpointRounding.AwayFromZero),
                    BatchOperation.Fill => cap,
                    _ => operand
                };
                if (after != before && (after < 0 || after > cap))
                {
                    rows.Add(new(id, title, detail, Format(before), after.ToString(), $"允许 0 至 {cap}", true) { Number = Number(id) });
                    continue;
                }
                var updated = after == before ? item : write(item, (long)after);
                if (after != before) changes.Add(id, updated);
                rows.Add(new(id, title, detail, Format(before), Format((long)after),
                    note?.Invoke(item, updated) ?? (limit is not null ? $"上限 {cap}" : ""), false) { Number = Number(id) });
            }
            var byId = rows.ToDictionary(row => row.Id);
            return new(rows.AsReadOnly(), ids =>
            {
                RequireCurrent();
                var selected = new Dictionary<int, T>();
                foreach (int id in ids.Distinct())
                {
                    if (!byId.TryGetValue(id, out var row)) throw new InvalidDataException($"找不到编号 {id} 的对象。");
                    if (row.Invalid) throw new InvalidDataException($"「{row.Name}」的{label}超出范围，{row.Note}。");
                    if (changes.TryGetValue(id, out var value)) selected.Add(id, value);
                }
                Commit(selected);
            });
        }
    }

    private void RequireCurrent()
    {
        if (history.Revision != _revision) throw new InvalidDataException("草稿已变化，请重新打开批量编辑。");
    }

    private void Commit(IReadOnlyDictionary<int, T> selected)
    {
        RequireCurrent();
        if (selected.Count == 0) throw new InvalidDataException("选中范围没有需要修改的对象。");
        history.TypingTarget = 0;
        apply(selected);
    }
}
