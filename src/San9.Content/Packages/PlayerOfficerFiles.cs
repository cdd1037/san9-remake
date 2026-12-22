using San9.Content.Scenarios;

namespace San9.Content.Packages;

public static class PlayerOfficerFiles
{
    public static async Task<OfficerDefaultsCatalog> LoadAsync(OfficerDefaultsCatalog shared, string? path, CancellationToken token)
        => path is null ? shared : Merge(shared, await PlayerDefinitionFiles.ReadOptionalAsync(path, token));

    public static OfficerDefaultsCatalog Merge(OfficerDefaultsCatalog shared, byte[]? playerFile)
    {
        if (playerFile is null) return shared;
        var effective = PlayerDataEdit.Read(playerFile).Apply(PlayerDataEdit.Officers, shared);
        Validate(effective);
        return effective;
    }

    private static void Validate(OfficerDefaultsCatalog personal)
    {
        if (personal.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion || personal.NextOfficerId < 0)
            throw new InvalidDataException("玩家武将库的版本或编号无效。");
        OfficerComposition.Index(personal.Officers);
    }

    public static PlayerDataEdit Describe(OfficerDefaultsCatalog baseline, OfficerDefaultsCatalog edited) =>
        PlayerDataEdit.Describe(PlayerDataEdit.Officers, baseline, edited);
}
