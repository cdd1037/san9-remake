using System.Text.Json;
using System.Text.Json.Serialization;

namespace San9.Content.Mods;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModManifest(string Id, string Name, string Version)
{
    [JsonRequired] public int FormatVersion { get; init; } = 1;
    public string Type { get; init; } = "extension";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public string[] Dependencies { get; init; } = [];
    public string[] LoadAfter { get; init; } = [];
    public string[] Conflicts { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AffectsGameplay { get; init; }
    public string? Assembly { get; init; }
    public bool UseHarmony { get; init; }
    public int HostApiVersion { get; init; } = 1;
    public string[] SupportedGameBuilds { get; init; } = [];
}

public sealed record InstalledMod(string Directory, ModManifest Manifest)
{
    public IReadOnlyDictionary<string, ModSetting> Schema { get; init; } = new Dictionary<string, ModSetting>();
    public IReadOnlyDictionary<string, JsonElement> Settings { get; internal init; } = new Dictionary<string, JsonElement>();
}
