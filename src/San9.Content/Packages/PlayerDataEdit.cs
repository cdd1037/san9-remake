using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using San9.Content.Mods;

namespace San9.Content.Packages;

/// <summary>Workspace edits use the same identity, set and ordering semantics as published mods.
/// IDs remain local until publication namespaces the whole group of documents.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlayerDataEdit(int SchemaVersion, string Target, JsonElement Operations)
{
    public const int CurrentSchemaVersion = 1;
    internal const string Rules = "sharedRules", Officers = "sharedOfficers";

    internal static PlayerDataEdit Describe<T>(string target, T baseline, T edited) where T : class
    {
        var options = ScenarioContentFiles.DataJsonOptions;
        return Describe(target, JsonSerializer.SerializeToNode(baseline, options)!, JsonSerializer.SerializeToNode(edited, options)!);
    }

    internal static PlayerDataEdit Describe(string target, JsonNode baseline, JsonNode edited) =>
        new(CurrentSchemaVersion, target, JsonSerializer.SerializeToElement(ModPatches.Diff(baseline, edited)));

    internal static PlayerDataEdit Read(JsonElement data) => data.Deserialize<PlayerDataEdit>(ScenarioContentFiles.DataJsonOptions)
        ?? throw new InvalidDataException("玩家修改记录为空。");

    internal T Apply<T>(string target, T baseline) where T : class
    {
        if (SchemaVersion != CurrentSchemaVersion || Target != target || Operations.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"玩家修改记录的类型或版本不匹配，预期 {target} 版本 {CurrentSchemaVersion}。");
        if (Operations.GetArrayLength() == 0) return baseline;
        var options = ScenarioContentFiles.DataJsonOptions;
        var original = JsonSerializer.SerializeToNode(baseline, options)!;
        var result = new ModPatches().Apply("player", target, original, JsonArray.Create(Operations)!);
        var effective = result.Deserialize<T>(options) ?? throw new InvalidDataException("玩家修改结果为空。");
        ContentStructure.Validate(effective);
        return effective;
    }
}
