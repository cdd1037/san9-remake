using System.Globalization;
using System.Text.Json;
using San9.Application.Persistence;
using San9.Content.Images;
using San9.Content.Authoring;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Authoring;

/// <summary>Append-only display reservations. Missing mods keep their slots. No gameplay data is written here.</summary>
internal sealed class NumberFile(string path)
{
    private sealed record Document(int SchemaVersion, Dictionary<string, Dictionary<string, int>> Numbers);
    private byte[]? _expected = File.Exists(path) ? File.ReadAllBytes(path) : null;
    private readonly Dictionary<string, Dictionary<string, int>> _groups = [];
    private bool _changed;

    public static NumberFile Open(string path)
    {
        var file = new NumberFile(path);
        if (file._expected is null) return file;
        var data = JsonSerializer.Deserialize<Document>(file._expected, PackageFiles.JsonOptions);
        if (data is not { SchemaVersion: 1, Numbers: not null }) throw new InvalidDataException("显示编号文件版本无效。");
        foreach (var (group, rows) in data.Numbers)
        {
            if (rows is null || rows.Values.Any(n => n is < 0 or >= CatalogIdentity.ModIdStart) || rows.Values.Distinct().Count() != rows.Count)
                throw new InvalidDataException($"显示编号无效或重复：{group}");
            file._groups.Add(group, rows);
        }
        return file;
    }

    public Dictionary<string, int> Group(string group)
    {
        if (!_groups.TryGetValue(group, out var rows)) _groups[group] = rows = [];
        return rows;
    }

    public void Assign(string group, IEnumerable<string> keys, long floor)
    {
        var rows = Group(group);
        long next = Math.Max(floor, (long)rows.Values.DefaultIfEmpty(-1).Max() + 1);
        foreach (string key in keys)
            if (!rows.ContainsKey(key))
            {
                Reserve(group, key, checked((int)next++));
            }
    }

    public void Reserve(string group, string key, int number)
    {
        if (number >= CatalogIdentity.ModIdStart) throw new InvalidDataException("可用的显示编号已用完。");
        Group(group).Add(key, number);
        _changed = true;
    }

    public void Publish()
    {
        if (!_changed) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var handle = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(path) != (_expected is not null) ||
            _expected is not null && !File.ReadAllBytes(path).AsSpan().SequenceEqual(_expected))
            throw new InvalidDataException("显示编号已被其他进程修改，请重新打开编辑器。");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, _groups), PackageFiles.JsonOptions);
        AtomicFile.Write(path, bytes);
        _expected = bytes;
        _changed = false;
    }
}

public sealed class EditorNumbers
{
    private readonly Dictionary<(DefinitionKind, int), int> _numbers = [];
    private readonly Dictionary<(DefinitionKind, int), string> _sources = [];
    private readonly Dictionary<DefinitionKind, long> _next = [];

    internal static DefinitionKind? Kind(string page) => page switch
    {
        "武将" or "武将安置" => DefinitionKind.Officer, "阵形" => DefinitionKind.Formation,
        "兵法" => DefinitionKind.Tactic, "爵位" => DefinitionKind.Rank,
        "官职" => DefinitionKind.Office, "宝物" => DefinitionKind.Treasure, _ => null
    };
    public int OnPage(string page, int id) => Kind(page) is { } kind ? Get(kind, id) : id;
    public int Get(DefinitionKind kind, int id) => _numbers.GetValueOrDefault((kind, id), id);
    public int Officer(int id) => Get(DefinitionKind.Officer, id);
    public int Tactic(int id) => Get(DefinitionKind.Tactic, id);
    public string Tooltip(DefinitionKind kind, int id) =>
        $"编号 {Get(kind, id)}　内部 ID {id}" +
        (_sources.TryGetValue((kind, id), out string? source) ? $"　来源模组 {source}" : "");
    internal long Next(DefinitionKind kind) => _next.GetValueOrDefault(kind);

    internal static EditorNumbers Open(PlayerContentPaths player, string officerPath, string definitionPath,
        OfficerDefaultsCatalog officers, ScenarioDefinitions definitions)
    {
        var result = new EditorNumbers();
        var file = NumberFile.Open(player.DisplayNumbers);
        void Register(DefinitionKind kind, IEnumerable<int> ids, long floor)
        {
            string group = kind.ToString().ToLowerInvariant();
            string path = kind == DefinitionKind.Officer ? officerPath : definitionPath;
            int[] current = ids.Distinct().ToArray();
            var rows = file.Group(group);
            var reserved = rows.Values.ToHashSet();
            var additions = new List<string>();
            foreach (int id in current)
            {
                string? source = player.SourceMod(path, group, id);
                if (source is not null) result._sources[(kind, id)] = source;
                if (id >= CatalogIdentity.ModIdStart || reserved.Contains(id))
                    additions.Add(id.ToString(CultureInfo.InvariantCulture));
            }
            file.Assign(group, additions, Math.Max(floor, (long)CatalogIdentity.LocalMaximum(current) + 1));
            foreach (var (key, value) in rows)
                if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
                    !result._numbers.TryAdd((kind, id), value))
                    throw new InvalidDataException($"显示编号文件中的身份无效或重复：{group}/{key}");
            result._next[kind] = (long)rows.Values.DefaultIfEmpty(-1).Max() + 1;
        }

        var info = definitions.Information;
        var people = officers.Officers;
        long personFloor = Math.Max(officers.NextOfficerId,
            (long)CatalogIdentity.LocalMaximum(people.SelectMany(p => new[] { p.ParentId, p.BloodlineId }).OfType<int>()) + 1);
        Register(DefinitionKind.Officer, people.Select(p => p.Id), personFloor);
        Register(DefinitionKind.Rank, info.Ranks.Select(p => p.Id), definitions.NextRankId);
        Register(DefinitionKind.Office, info.Offices.Select(p => p.Id), definitions.NextOfficeId);
        Register(DefinitionKind.Treasure, info.Treasures.Select(p => p.Id), definitions.NextTreasureId);
        Register(DefinitionKind.Formation, info.Formations.Select(p => p.Id)
            .Concat((definitions.Military?.Formations ?? []).Select(p => p.Id)), definitions.NextFormationId);
        Register(DefinitionKind.Tactic, info.Tactics.Select(p => p.Id)
            .Concat((definitions.Military?.Tactics ?? []).Select(p => p.Id)), definitions.NextTacticId);
        file.Publish();
        return result;
    }
}

/// <summary>Portrait keys survive changes to the order of packs and the PNG version.</summary>
public sealed class PortraitNumbers
{
    private readonly NumberFile _file;
    private readonly Dictionary<string, int> _numbers;
    private int _next;
    private PortraitNumbers(NumberFile file, int floor)
    {
        _file = file;
        _numbers = file.Group("portrait");
        _next = Math.Max(floor, checked(_numbers.Values.DefaultIfEmpty(-1).Max() + 1));
    }

    public int Get(PortraitDefinition portrait) => _numbers.GetValueOrDefault(portrait.Image.Id, portrait.Id);
    public string Label(PortraitDefinition portrait) => portrait.DisplayName is { } name
        ? $"{name}  #{Get(portrait)}" : Get(portrait).ToString(CultureInfo.InvariantCulture);
    internal void Add(string key) => _file.Reserve("portrait", key, _next++);
    internal void Publish() => _file.Publish();

    public static PortraitNumbers Open(string root, IEnumerable<PortraitDefinition> portraits)
    {
        var file = NumberFile.Open(Path.Combine(root, "display-numbers.json"));
        int floor = checked(portraits.Where(p => p.DisplayName is null).Select(p => p.Id).DefaultIfEmpty(-1).Max() + 1);
        file.Assign("portrait", portraits.Where(p => p.DisplayName is not null).Select(p => p.Image.Id), floor);
        file.Publish();
        return new(file, floor);
    }
}
