using System.Text.Json;
using Godot;
using San9.Content.Original;
using San9.Content.Packages;

namespace San9.Client.Godot;

internal sealed record OriginalLocation(string Directory, bool OriginalTextEdits = true);

internal static class ContentSourceService
{
    internal static async Task<OriginalLocation?> LocateAsync(ClientOptions options, string settings, CancellationToken token)
    {
        if (options.PackageRoot is not null || options.ExplicitContentRoot) return null;
        if (options.GameDirectory is { } game) return new(game);
        if (File.Exists(settings))
            return await PackageFiles.ReadAsync<OriginalLocation>(settings, token);
        if (File.Exists(Path.Combine(options.ContentRoot, "catalog.json"))) return null;
        string? steam = await Task.Run(OriginalContent.FindSteamDirectory, token);
        return steam is null ? null : new(steam);
    }

    internal static Task<ContentMount> OpenAsync(ClientOptions options, OriginalLocation? location, IProgress<string> progress,
        CancellationToken token)
    {
        if (location is not null)
            return Task.Run(() => OriginalContent.OpenAsync(location.Directory, location.OriginalTextEdits,
                progress.Report, token, message => GD.PushWarning(message)), token);
        if (options.PackageRoot is null && !File.Exists(Path.Combine(options.ContentRoot, "catalog.json")))
            throw new InvalidDataException("未找到游戏内容，请选择原版安装目录。");
        return Task.FromResult(ContentMount.Package(options.ContentRoot));
    }

    internal static void Remember(string settings, OriginalLocation location)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        string pending = settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(pending, JsonSerializer.SerializeToUtf8Bytes(location, PackageFiles.JsonOptions));
            File.Move(pending, settings, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
