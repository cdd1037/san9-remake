using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using San9.Application.Persistence;
using San9.Client.Godot.Persistence;

namespace San9.Client.Godot;

internal sealed record StartupNotice(string Id, DateOnly Published, string Title, string Body, bool Important = false)
{
    private static readonly Lazy<IReadOnlyList<StartupNotice>> Catalog = new(Load);
    public static IReadOnlyList<StartupNotice> Active => Catalog.Value;

    private static IReadOnlyList<StartupNotice> Load()
    {
        const string file = "notices.json";
        if (OS.HasFeature("template"))
        {
            string path = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, file);
            if (File.Exists(path))
            {
                try { return Parse(File.ReadAllText(path, Encoding.UTF8)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                { GD.PushWarning($"读取 {path} 失败，使用随包公告：{e.Message}"); }
            }
        }
        return Parse(global::Godot.FileAccess.GetFileAsString("res://" + file));
    }

    private sealed record Entry(string Id, DateOnly Published, string Title, string[] Body, bool Important);

    internal static IReadOnlyList<StartupNotice> Parse(string json)
    {
        var entries = JsonSerializer.Deserialize<Entry[]>(json, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        });
        if (entries is not { Length: > 0 }) throw new InvalidDataException("公告列表为空。");
        var notices = new List<StartupNotice>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Id) || entry.Id.Length > 96 ||
                entry.Id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('-' or '_')) ||
                !ids.Add(entry.Id))
                throw new InvalidDataException($"公告编号无效或重复：{entry?.Id}");
            if (entry.Published == default || string.IsNullOrWhiteSpace(entry.Title) ||
                entry.Body is null || entry.Body.Any(line => line is null) || entry.Body.All(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"公告日期、标题或正文无效：{entry.Id}");
            notices.Add(new(entry.Id, entry.Published, entry.Title, string.Join('\n', entry.Body), entry.Important));
        }
        return notices;
    }

    private string Receipt(ClientDataPaths paths) => Path.Combine(paths.Notices, Id + ".ack");
    public bool IsAcknowledged(ClientDataPaths paths) => File.Exists(Receipt(paths));
    public bool NeedsConfirmation(ClientDataPaths paths) => Important && !IsAcknowledged(paths);
    public void Acknowledge(ClientDataPaths paths, Action<string> warn)
    {
        try { AtomicFile.Write(Receipt(paths), []); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { warn($"公告已读记录保存失败：{error.Message}"); }
    }
}
