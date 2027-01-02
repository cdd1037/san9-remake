using San9.Content.Packages;
using San9.Content.Text;

namespace San9.Importer.San9PkTc101.Packages;

public static class ContentCatalogImporter
{
    public static async Task ImportAsync(string gameDirectory, string output, Action<string>? progress = null, CancellationToken token = default,
        bool openingOnly = false, bool originalTextEdits = true)
    {
        var source = await San9ImportSource.OpenAsync(gameDirectory, token, originalTextEdits);
        using var operation = ImportOperation.Acquire(output);
        await ImportCoreAsync(operation, source, output, progress, token, openingOnly);
    }

    internal static async Task ImportCoreAsync(ImportOperation operation, San9ImportSource source, string output, Action<string>? progress,
        CancellationToken token, bool openingOnly = false)
    {
        operation.RequireOutput(output);
        output = Path.GetFullPath(output);
        using var publication = new ContentPublication();
        var catalog = OriginalCatalog.Create(openingOnly
            ? (await ContentCatalogFiles.LoadBaseAsync(output, token)).SharedMap : SharedPlaceImporter.Reference);
        string textureRoot = PackageFiles.Resolve(output, catalog.Textures);
        var textures = await source.LoadTexturesAsync(textureRoot, token);
        var messages = source.Messages("M_MsgPK.s9", "messages", token).Messages;
        MessageDefinition Message(int id) => new(MessageGraph.Simplify(messages[$"messages.{id}"].Nodes));
        var opening = OriginalCatalog.ReadOpening(source, textures, output, Message);
        var flags = OriginalCatalog.ReadFlags(source, textures);
        var sites = new SharedMapSites([], []);
        var defaults = openingOnly ? null : OriginalCatalog.ReadShared(source, textures, sites, token);
        OriginalPublication? shared = null;
        foreach (var entry in catalog.Scenarios)
        {
            token.ThrowIfCancellationRequested();
            string file = OriginalCatalog.FileName(entry);
            string path = PackageFiles.Resolve(output, entry.Package);
            var preview = OriginalCatalog.ReadPreview(entry, source.Scenario(file).Read(San9ScenarioArchive.ReadHeader), Message);
            if (defaults is null)
            {
                await ScenarioContentFiles.WritePreviewAsync(path, preview, token, publication);
                progress?.Invoke($"Refreshed scenario preview: {entry.Id}.");
            }
            else
            {
                var compiled = ClientContentCompiler.Compile(source, file, textureRoot, textures, path, false, token,
                    preview, defaults.Display, defaults.Biographies);
                SharedPlaceImporter.Collect(sites, compiled.Content.Scenario, compiled.Content.Text);
                shared ??= await OriginalPublication.StageSharedAsync(output, defaults, compiled.Content, publication, token);
                await ClientContentImporter.StageAsync(path, compiled, publication, false, progress, token, shared);
                progress?.Invoke($"Prepared {entry.Id}: {preview.Year}/{preview.Month} ({preview.CategoryId}).");
            }
            source.ReleaseScenario(file);
        }
        await Publish(catalog.Opening, opening);
        await Publish(catalog.OfficerFlags, flags);
        if (!openingOnly) await Publish(SharedPlaceImporter.Reference.Locations, sites);
        await Publish("catalog.json", catalog);

        publication.Commit(token);
        progress?.Invoke("Published complete scenario catalog.");

        Task Publish<T>(string path, T value) => publication.StageAsync(PackageFiles.Resolve(output, path), value, PackageFiles.JsonOptions, token);
    }
}
