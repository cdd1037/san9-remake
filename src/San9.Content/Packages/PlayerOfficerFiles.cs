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
        return Merge(shared, Read(playerFile));
    }

    internal static OfficerDefaultsCatalog Read(byte[] playerFile)
    {
        var personal = JsonSerializer.Deserialize<OfficerDefaultsCatalog>(playerFile, ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("玩家武将库为空。");
        ContentStructure.Validate(personal);
        if (personal.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion || personal.NextOfficerId < 0)
            throw new InvalidDataException("玩家武将库的版本或编号无效。");
        OfficerComposition.Index(personal.Officers);
        return personal;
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

    public static OfficerDefaultsCatalog Describe(OfficerDefaultsCatalog baseline, OfficerDefaultsCatalog edited)
    {
        var originals = OfficerComposition.Index(baseline.Officers);
        return edited with { Officers = edited.Officers.Where(p => !ContentComparison.Equal(originals.GetValueOrDefault(p.Id), p)).ToArray() };
    }
}
