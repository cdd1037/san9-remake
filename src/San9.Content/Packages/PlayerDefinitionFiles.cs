namespace San9.Content.Packages;

/// <summary>File primitives for player overlays and legacy sidecars.</summary>
public static class PlayerDefinitionFiles
{
    public static string PlayerPath(string definitionPath) =>
        definitionPath.EndsWith(".player.json", StringComparison.OrdinalIgnoreCase) ? definitionPath : Path.ChangeExtension(definitionPath, ".player.json");

    public static string ActivePath(string definitionPath, PlayerContentPaths? player = null) =>
        player?.ActivePath(definitionPath) ?? definitionPath;

    internal static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static async Task<byte[]?> ReadOptionalAsync(string path, CancellationToken token = default)
    {
        try { return await PackageFiles.ReadBytesAsync(path, token); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
