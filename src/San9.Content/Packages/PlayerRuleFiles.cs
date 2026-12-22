using System.Text.Json;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

/// <summary>Reapplies a player's shared rule changes to the installed baseline.</summary>
public static class PlayerRuleFiles
{
    public static PlayerDataEdit Describe(ScenarioDefinitions baseline, ScenarioDefinitions edited) =>
        PlayerDataEdit.Describe(PlayerDataEdit.Rules, baseline, edited);

    public static async Task<ScenarioDefinitions> LoadAsync(string path, PlayerContentPaths? player, CancellationToken token,
        Func<string, CancellationToken, Task<byte[]?>>? read = null)
    {
        read ??= PlayerDefinitionFiles.ReadOptionalAsync;
        string baselinePath = player?.OwnedPath(path) ?? path;
        byte[] baselineBytes = await read(baselinePath, token) ?? throw new FileNotFoundException("缺少共享规则。", baselinePath);
        var baseline = Parse<ScenarioDefinitions>(baselineBytes);
        if (player is null) return baseline;
        byte[]? edits = await read(player.PlayerPath(path), token);
        return edits is null ? baseline : Apply(baseline, PlayerDataEdit.Read(edits));
    }

    private static T Parse<T>(byte[] bytes)
    {
        var value = JsonSerializer.Deserialize<T>(PackageFiles.JsonPayload(bytes).Span, ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("玩家规则资料为空。");
        ContentStructure.Validate(value);
        return value;
    }

    public static ScenarioDefinitions Apply(ScenarioDefinitions baseline, PlayerDataEdit edit)
    {
        var effective = edit.Apply(PlayerDataEdit.Rules, baseline);
        if (effective.SchemaVersion != baseline.SchemaVersion)
            throw new InvalidDataException("玩家修改不能改变基础规则版本。");
        return effective;
    }
}
