using System.Text.Json;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

public static class PlayerOfficerFiles
{
    public static async Task<OfficerDefaultsCatalog> LoadAsync(OfficerDefaultsCatalog shared, string? path, CancellationToken token)
        => path is null ? shared : Merge(shared, await PlayerDefinitionFiles.ReadOptionalAsync(path, token));

    public static OfficerDefaultsCatalog Merge(OfficerDefaultsCatalog shared, byte[]? playerFile)
    {
        if (playerFile is null) return shared;
        using var document = JsonDocument.Parse(PackageFiles.JsonPayload(playerFile));
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object) throw new InvalidDataException("玩家武将修改格式无效。");
        if (!data.TryGetProperty("target", out _)) return Merge(shared, Read(playerFile));
        var effective = PlayerDataEdit.Read(data).Apply(PlayerDataEdit.Officers, shared);
        Validate(effective);
        return effective;
    }

    internal static OfficerDefaultsCatalog Read(byte[] playerFile)
    {
        var personal = JsonSerializer.Deserialize<OfficerDefaultsCatalog>(PackageFiles.JsonPayload(playerFile).Span, ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("玩家武将库为空。");
        ContentStructure.Validate(personal);
        Validate(personal);
        return personal;
    }

    private static void Validate(OfficerDefaultsCatalog personal)
    {
        if (personal.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion || personal.NextOfficerId < 0)
            throw new InvalidDataException("玩家武将库的版本或编号无效。");
        OfficerComposition.Index(personal.Officers);
    }

    internal static OfficerDefaultsCatalog Merge(OfficerDefaultsCatalog shared, OfficerDefaultsCatalog personal)
    {
        var officers = OfficerComposition.Index(shared.Officers);
        foreach (var profile in personal.Officers) officers[profile.Id] = profile;
        return shared with
        {
            Officers = officers.Values.ToArray(),
            ContentSetId = personal.ContentSetId,
            NextOfficerId = Math.Max(shared.NextOfficerId, personal.NextOfficerId)
        };
    }

    public static PlayerDataEdit Describe(OfficerDefaultsCatalog baseline, OfficerDefaultsCatalog edited) =>
        PlayerDataEdit.Describe(PlayerDataEdit.Officers, baseline, edited);
}
