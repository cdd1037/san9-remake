using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using San9.Content.Interface;
using San9.Content.Maps;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Content.Packages;

public sealed record ScenarioContentManifest(int SchemaVersion,
    TextureDependency Textures, string Map, string Scenario, string Text, string[] Messages, string Illustrations)
{
    [System.Text.Json.Serialization.JsonRequired] public string Definitions { get; init; } = "definitions.json";
    [System.Text.Json.Serialization.JsonRequired] public string OfficerDefaults { get; init; } = "officer-defaults.json";
    [System.Text.Json.Serialization.JsonRequired] public string Geography { get; init; } = "geography.json";
    public string? Locations { get; init; }
    public ScenarioPreviewEntry? Preview { get; init; }
    public string? OpeningMovie { get; init; }
    public string? SharedText { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public string ResourceRoot { get; init; } = ".";
    [System.Text.Json.Serialization.JsonRequired] public string Presentation { get; init; } = "presentation.json";
    [System.Text.Json.Serialization.JsonRequired] public string? SharedMessages { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public string[] MessageOverrides { get; init; } = [];
}

public sealed record StaticTextContent(int SchemaVersion, Dictionary<string, string> Entries)
{
    public string? SharedCommands { get; init; }

    public StaticTextContent WithShared(IReadOnlyDictionary<string, string> common, IReadOnlyDictionary<string, string>? labels)
    {
        var entries = new Dictionary<string, string>(common, StringComparer.Ordinal);
        if (labels is not null)
            foreach (var (key, value) in labels)
                if (!entries.TryAdd(key, value)) throw new InvalidDataException($"Duplicate shared map label: {key}.");
        foreach (var (key, value) in Entries) entries[key] = value;
        return this with { Entries = entries };
    }

    public StaticTextContent WithCommands(IReadOnlyDictionary<string, string> commands)
    {
        SharedCommandText.Validate(commands);
        var entries = new Dictionary<string, string>(commands);
        foreach (var (key, value) in Entries)
        {
            if (SharedCommandText.IsCommandKey(key) && !commands.ContainsKey(key))
                throw new InvalidDataException($"Unknown scenario command override: {key}.");
            entries[key] = value;
        }
        CommandText.Validate(new(SchemaVersion, entries));
        return this with { Entries = entries };
    }

    [System.Text.Json.Serialization.JsonRequired]
    public Dictionary<int, MessagePersonProfile> MessagePeople { get; init; } = [];
    [System.Text.Json.Serialization.JsonRequired] public string[] MessageTags { get; init; } = [];
}

/// <summary>Disk contract for a scenario; the assembled model remains independent of file layout.</summary>
public static class ScenarioContentFiles
{
    public static JsonSerializerOptions DataJsonOptions { get; } = CreateDataOptions();

    // A misspelled property in hand-edited data must never vanish on the next save.
    public static JsonSerializerOptions EditorJsonOptions { get; } = new(DataJsonOptions)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static JsonSerializerOptions MessageJsonOptions { get; } = new(DataJsonOptions)
    { WriteIndented = true, Converters = { new MessageFileJsonConverter() } };

    private static JsonSerializerOptions CreateDataOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            // These constructor parameters explicitly default to null. Required nullable
            // state fields must still be written, including when their value is null.
            foreach (var property in type.Properties)
                if (type.Type == typeof(MessageExpression) && property.Name is "binding" or "number" or "arguments"
                    || type.Type == typeof(MessageValue) && property.Name == "format")
                    property.ShouldSerialize = (_, value) => value is not null;
        });
        return new(PackageFiles.JsonOptions) { WriteIndented = false, TypeInfoResolver = resolver };
    }

    /// <summary>Reads only the lightweight package entry, without following its data dependencies.</summary>
    public static async Task<ScenarioPreviewEntry> LoadPreviewAsync(string root, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var manifest = await ReadManifestAsync(root, token, player: player);
        return manifest.Preview ?? throw new InvalidDataException("Scenario package has no selection preview.");
    }

    /// <summary>Refreshes selection metadata without loading or rewriting the world dependencies.</summary>
    public static async Task WritePreviewAsync(string root, ScenarioPreviewEntry preview, CancellationToken token = default,
        ContentPublication? publication = null)
    {
        using var own = publication is null ? new ContentPublication() : null;
        var batch = publication ?? own!;
        var manifest = await ReadManifestAsync(root, token, usePlayerManifest: false);
        if (!ContentComparison.Equal(manifest.Preview, preview))
            await batch.StageAsync(Path.Combine(root, "content.json"), manifest with { Preview = preview }, PackageFiles.JsonOptions, token);
        batch.AfterCommit(() => File.Delete(Path.Combine(root, "preview.json")));
        own?.Commit(token);
    }

    /// <summary>Replaces only command-interface text in matching-format packages; all other data stays published as-is.</summary>
    public static async Task<int> WriteCommandTextAsync(IReadOnlyList<string> roots,
        IReadOnlyDictionary<string, string> entries, CancellationToken token = default,
        string? resourceRoot = null, string? sharedPath = null)
    {
        if ((resourceRoot is null) != (sharedPath is null)) throw new ArgumentException("Specify both shared path and resource root.");
        using var publication = new ContentPublication();
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var written = new HashSet<string>(pathComparer);
        if (resourceRoot is not null) resourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resourceRoot));
        int changed = 0;
        if (sharedPath is null) SharedCommandText.Validate(entries);
        else if (await new SharedCommandText(sharedPath, entries).StageAsync(resourceRoot!, publication, token)) changed++;
        foreach (string root in roots)
        {
            token.ThrowIfCancellationRequested();
            var manifest = await ReadManifestAsync(root, token, usePlayerManifest: false);
            string resources = ResolveResourceRoot(root, manifest.ResourceRoot);
            if (resourceRoot is not null && !pathComparer.Equals(resourceRoot, Path.TrimEndingDirectorySeparator(resources)))
                throw new InvalidDataException("Scenario uses a different command text resource root.");
            string path = PackageFiles.Resolve(resources, manifest.Text);
            if (!written.Add(path)) continue;
            var text = await PackageFiles.ReadAsync<StaticTextContent>(path, token);
            if (text.SchemaVersion != TextCatalog.CurrentSchemaVersion)
                throw new InvalidDataException("Unsupported text version; reconvert the package.");
            if (text.SharedCommands is not null)
            {
                if (text.SharedCommands != sharedPath) throw new InvalidDataException("Unexpected shared command text reference.");
                _ = text.WithCommands(entries);
                continue;
            }
            var replacement = text.Entries.Where(p => !SharedCommandText.IsCommandKey(p.Key)).ToDictionary();
            if (sharedPath is null)
            {
                if (text.Entries.Count - replacement.Count == entries.Count &&
                    entries.All(p => text.Entries.TryGetValue(p.Key, out var value) && value == p.Value)) continue;
                foreach (var (key, value) in entries) replacement.Add(key, value);
            }
            await publication.StageAsync(path, text with { Entries = replacement, SharedCommands = sharedPath }, DataJsonOptions, token);
            changed++;
        }
        publication.Commit(token);
        return changed;
    }

    /// <summary>Publishes shared inputs and rebuilt worlds together, preserving map and presentation resources.</summary>
    public static async Task WriteWorldsAsync(string resourceRoot, SharedScenarioData shared,
        IReadOnlyList<(string Package, ScenarioInitialState Scenario, TextCatalog Text)> worlds, CancellationToken token = default,
        SharedMapReference? sharedMap = null, SharedMapSites? sites = null)
    {
        shared.Validate();
        resourceRoot = Path.GetFullPath(resourceRoot);
        using var publication = new ContentPublication();
        List<(string Path, ScenarioContentManifest Manifest)> manifests = [];
        var maps = new Dictionary<string, MapDefinition>(StringComparer.Ordinal);
        var checkedGeographies = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (sharedMap is not null)
        {
            await publication.StageAsync(PackageFiles.Resolve(resourceRoot, sharedMap.Locations), sites ?? throw new ArgumentNullException(nameof(sites)), DataJsonOptions, token);
            var catalog = await ContentCatalogFiles.LoadBaseAsync(resourceRoot, token);
            await publication.StageAsync(Path.Combine(resourceRoot, "catalog.json"), catalog with { SharedMap = sharedMap }, PackageFiles.JsonOptions, token);
        }
        await ScenarioDataFiles.WriteSharedAsync(resourceRoot, shared, token, publication);
        foreach (var (package, scenario, texts) in worlds)
        {
            string root = PackageFiles.Resolve(resourceRoot, package);
            // Read publication metadata only; the old world is never interpreted.
            var layout = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "content.json"), token))!.AsObject();
            if (layout["schemaVersion"]?.GetValue<int>() < ScenarioContent.CurrentSchemaVersion && !layout.ContainsKey("openingMovie"))
                throw new InvalidDataException("Reimport content to move opening movies to the scenario manifests before rebuilding worlds.");
            layout["definitions"] = shared.DefinitionsPath;
            layout["officerDefaults"] = shared.OfficersPath;
            layout["geography"] = shared.GeographyPath;
            var manifest = layout.Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions)
                ?? throw new InvalidDataException("Empty scenario manifest.");
            scenario.Validate();
            if (ResolveResourceRoot(root, manifest.ResourceRoot) != resourceRoot)
                throw new InvalidDataException("Rebuilt scenario uses a different publication root.");
            if (manifest.Preview is { } preview && (preview.Id != scenario.ScenarioId || preview.Year != scenario.Year || preview.Month != scenario.Month))
                throw new InvalidDataException("Rebuilt world differs from scenario selection metadata.");
            var state = shared.Describe(scenario, texts);
            if (sharedMap is null)
                await publication.StageAsync(PackageFiles.Resolve(resourceRoot, manifest.Scenario), state, DataJsonOptions, token);
            else
            {
                manifest = manifest with { Locations = sharedMap.Locations };
                await publication.StageAsync(PackageFiles.Resolve(resourceRoot, manifest.Scenario), SharedMapSites.StateOnly(state), DataJsonOptions, token);
                var mapPath = PackageFiles.Resolve(resourceRoot, manifest.Map);
                var map = await PackageFiles.ReadAsync<ScenarioMapManifest>(mapPath, token);
                // The shared map is not rebuilt by this operation. Never stamp a new cache key
                // on a projection compiled for a different layout, even if all city IDs match.
                string? inputHash = null;
                if (shared.Geography.Military is not null)
                {
                    if (!maps.TryGetValue(map.Definition, out var authored))
                        maps[map.Definition] = authored = await PackageFiles.ReadAsync<MapDefinition>(
                            PackageFiles.Resolve(resourceRoot, map.Definition), token);
                    var mapLayout = map with { Buildings = sites!.Buildings(state.Settlements.Select(s => s.Id)) };
                    var effective = mapLayout.ApplyLayout(authored, state, shared.Definitions);
                    string hash = MapGeographyCompiler.InputHash(effective, shared.Geography, state, shared.Definitions);
                    if (!checkedGeographies.TryGetValue(hash, out bool matches))
                    {
                        var projection = MapGeographyCompiler.Compile(effective, shared.Geography, state,
                            shared.Definitions, token);
                        checkedGeographies[hash] = matches = ContentComparison.Equal(shared.Geography, projection);
                    }
                    if (matches) inputHash = hash;
                }
                await publication.StageAsync(mapPath, map with { Buildings = [], GeographyInputHash = inputHash }, DataJsonOptions, token);
            }
            manifests.Add((Path.GetRelativePath(resourceRoot, Path.Combine(root, "content.json")),
                manifest with { SchemaVersion = ScenarioContent.CurrentSchemaVersion }));
        }
        // All dependency and world files precede every entry point. Publish rolls
        // back the whole batch if replacing any file fails.
        foreach (var (path, manifest) in manifests)
            await publication.StageAsync(PackageFiles.Resolve(resourceRoot, path), manifest, PackageFiles.JsonOptions, token);
        token.ThrowIfCancellationRequested();
        publication.Commit(token);
    }

    /// <summary>Reads the authored state needed for force selection without unrelated rules or presentation data.</summary>
    public static async Task<ScenarioSelectionContent> LoadSelectionAsync(string root, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var manifest = await ReadManifestAsync(root, token, player: player);
        if (PackageOverlay.Scenario(root, player) is { } readers)
        {
            var direct = await Task.Run(() => readers.Draft(token), token);
            return new(ScenarioSelectionState.From(direct.Scenario), direct.Text, direct.IllustrationRoles);
        }
        return await ReadSelectionAsync(manifest, ResolveResourceRoot(root, manifest.ResourceRoot), token, player);
    }

    public static async Task<ScenarioContentManifest> ReadManifestAsync(string root, CancellationToken token = default, bool usePlayerManifest = true, PlayerContentPaths? player = null)
    {
        // Check the version before interpreting the layout, including older monolithic files.
        string path = Path.Combine(root, "content.json");
        string baselinePath = player?.OwnedPath(path) ?? path;
        string active = usePlayerManifest ? PlayerDefinitionFiles.ActivePath(path, player) : baselinePath;
        token.ThrowIfCancellationRequested();
        if (PackageFiles.Model<ScenarioContentManifest>(active) is { } manifest) return manifest;
        await using var stream = PackageFiles.OpenRead(active);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return ReadManifest(document);
    }

    internal static ScenarioContentManifest ReadManifest(JsonDocument document)
    {
        if (!document.RootElement.TryGetProperty("schemaVersion", out var version)
            || !version.TryGetInt32(out int number) || number != ScenarioContent.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported scenario content version; reconvert the package.");
        var manifest = document.Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("Empty scenario manifest.");
        ContentStructure.Validate(manifest);
        return manifest;
    }

    private static async Task<T> ReadDataAsync<T>(string resourceRoot, string relative, CancellationToken token)
    {
        await using var file = PackageFiles.OpenRead(PackageFiles.Resolve(resourceRoot, relative));
        var value = await JsonSerializer.DeserializeAsync<T>(file, DataJsonOptions, token)
            ?? throw new InvalidDataException($"Empty content file: {relative}");
        ContentStructure.Validate(value);
        return value;
    }

    /// <summary>Reads presentation bindings without loading world, map or texture dependencies.</summary>
    public static async Task<CommandPresentation> LoadPresentationAsync(string root, ScenarioContentManifest manifest,
        CancellationToken token = default) => (await ReadDataAsync<CommandPresentation>(
            ResolveResourceRoot(root, manifest.ResourceRoot), manifest.Presentation, token)) with { OpeningMovie = manifest.OpeningMovie };

    private static async Task<ScenarioSelectionContent> ReadSelectionAsync(ScenarioContentManifest manifest, string resourceRoot, CancellationToken token, PlayerContentPaths? player)
    {
        var (scenario, profiles, sites) = await ScenarioDataFiles.LoadSelectionWithProfilesAsync(resourceRoot, manifest, token, player);
        if (scenario.SchemaVersion != ScenarioInitialState.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported scenario state version; reconvert the package.");
        var display = await ReadSelectionDisplayAsync(manifest, resourceRoot, profiles, sites, token);
        return new(scenario, display.Text, display.IllustrationRoles);
    }

    internal static async Task<(TextCatalog Text, Dictionary<string, string> IllustrationRoles)> ReadSelectionDisplayAsync(
        ScenarioContentManifest manifest, string resourceRoot, OfficerDefaults[] profiles, SharedMapSites? sites, CancellationToken token)
    {
        var text = await ReadTextAsync(resourceRoot, manifest, sites, token);
        var illustrations = await ReadDataAsync<Dictionary<string, string>>(resourceRoot, manifest.Illustrations, token);
        return (OfficerComposition.ProjectText(ScenarioText(text, manifest.Preview), profiles), OfficerComposition.ProjectPortraits(illustrations, profiles));
    }

    private static async Task<StaticTextContent> ReadTextAsync(string resourceRoot, ScenarioContentManifest manifest, SharedMapSites? sites, CancellationToken token)
    {
        var text = await ReadDataAsync<StaticTextContent>(resourceRoot, manifest.Text, token);
        if (manifest.SharedText is { } shared)
            text = text.WithShared(await ReadDataAsync<Dictionary<string, string>>(resourceRoot, shared, token), sites?.Labels);
        return text.SharedCommands is { } library
            ? text.WithCommands(await ReadDataAsync<Dictionary<string, string>>(resourceRoot, library, token)) : text;
    }

    private static TextCatalog ScenarioText(StaticTextContent text, ScenarioPreviewEntry? preview)
    {
        var entries = new Dictionary<string, string>(text.Entries);
        if (preview is not null) entries[TextCatalog.ScenarioTitleKey] = MessageMarkup.Escape(preview.Title);
        return new(text.SchemaVersion, entries) { MessagePeople = text.MessagePeople, MessageTags = text.MessageTags };
    }

    public static async Task<ScenarioContent> LoadAsync(string root, CancellationToken token = default, PlayerContentPaths? player = null) =>
        await LoadAsync(root, await ReadManifestAsync(root, token, player: player), token, player: player);

    internal static async Task<ScenarioContent> LoadAsync(string root, ScenarioContentManifest manifest, CancellationToken token, PlayerContentPaths? player = null)
    {
        string resourceRoot = ResolveResourceRoot(root, manifest.ResourceRoot);
        Task<T> Read<T>(string relative) => ReadDataAsync<T>(resourceRoot, relative, token);
        if (PackageOverlay.Scenario(root, player) is { } readers)
        {
            var direct = await Task.Run(() => readers.Read(token), token);
            var bindings = direct.Presentation;
            if (bindings.Battle is { } catalog)
                bindings = bindings with { Battle = catalog.BindCatalog(direct.Scenario.Information) };
            return direct with { ResourceRoot = resourceRoot, Presentation = bindings };
        }
        // Compose display and domain geography from the same effective map.
        var scenarioTask = Task.Run(() => ScenarioDataFiles.LoadScenarioWithProfilesAsync(resourceRoot, manifest, token, includeMap: true, player: player), token);
        var displayTask = Task.Run(async () =>
        {
            var illustrations = await Read<Dictionary<string, string>>(manifest.Illustrations);
            var presentation = await LoadPresentationAsync(root, manifest, token);
            return (Illustrations: illustrations, Presentation: presentation);
        }, token);
        var messagesTask = Task.Run(async () =>
        {
            Dictionary<string, MessageDefinition> messages = new(StringComparer.Ordinal);
            foreach (string path in manifest.Messages)
            foreach (var (key, definition) in await Read<Dictionary<string, MessageDefinition>>(path))
                if (!messages.TryAdd(key, definition))
                    throw new InvalidDataException($"Duplicate message key {key} in {path}.");
            var shared = manifest.SharedMessages is { } library
                ? await MessageLibraryFiles.LoadAsync(PackageFiles.Resolve(resourceRoot, library), token) : [];
            return ComposeMessages(shared, messages, manifest.MessageOverrides);
        }, token);
        // Observe every branch before returning, including when one fails or is cancelled.
        await Task.WhenAll(scenarioTask, displayTask, messagesTask);
        var display = await displayTask;
        var (scenario, profiles, map, sites) = await scenarioTask;
        var text = await ReadTextAsync(resourceRoot, manifest, sites, token);
        var presentation = display.Presentation;
        if (presentation.Battle is { } battle)
            presentation = presentation with { Battle = battle.BindCatalog(scenario.Information) };
        return new(ScenarioContent.CurrentSchemaVersion, manifest.Textures, map!, scenario,
            OfficerComposition.ProjectText(ScenarioText(text, manifest.Preview) with { Messages = await messagesTask }, profiles), OfficerComposition.ProjectPortraits(display.Illustrations, profiles))
            { Presentation = presentation, ResourceRoot = resourceRoot, Preview = manifest.Preview };
    }

    public static async Task WriteAsync(string root, ScenarioContent content, CancellationToken token = default,
        IReadOnlyDictionary<string, string>? messageGroups = null, string? resourceRoot = null,
        SharedMessageLibrary? sharedMessages = null, IReadOnlyCollection<string>? messageOverrides = null,
        SharedMapDefinition? sharedMap = null, SharedScenarioData? sharedScenario = null, ContentPublication? publication = null, string? locations = null,
        long minimumNextOfficerId = 0, long minimumNextTreasureId = 0, SharedCommandText? sharedCommands = null,
        SharedDisplayContent? sharedDisplay = null)
    {
        using var own = publication is null ? new ContentPublication() : null;
        var batch = publication ?? own!;
        if (content.SchemaVersion != ScenarioContent.CurrentSchemaVersion) throw new InvalidDataException("Unsupported scenario content version.");
        if (content.Map.Definition.SchemaVersion != MapDefinition.CurrentSchemaVersion) throw new InvalidDataException("Unsupported map definition version.");
        if (messageGroups is not null && messageGroups.Keys.Any(key => !content.Text.Messages.ContainsKey(key)))
            throw new InvalidDataException("Message grouping contains an unknown message key.");
        root = Path.GetFullPath(root);
        resourceRoot = Path.GetFullPath(resourceRoot ?? root);
        string relativeRoot = Path.GetRelativePath(root, resourceRoot).Replace('\\', '/');
        _ = ResolveResourceRoot(root, relativeRoot);
        string ownPrefix = resourceRoot == root ? "" : Path.GetRelativePath(resourceRoot, root).Replace('\\', '/') + "/";
        if (sharedMap is not null && JsonSerializer.Serialize(sharedMap.Definition, DataJsonOptions)
            != JsonSerializer.Serialize(content.Map.Definition, DataJsonOptions))
            throw new InvalidDataException("Scenario geography differs from its explicitly referenced shared map.");
        string mapDefinitionPath = sharedMap?.Path ?? ownPrefix + "map-definition.json";
        var scenarioData = sharedScenario ?? SharedScenarioData.From(content.Scenario, ownPrefix + "definitions.json",
            ownPrefix + "officer-defaults.json", ownPrefix + "geography.json", content.Text, minimumNextOfficerId, minimumNextTreasureId);
        var reusablePaths = scenarioData.ResolvePaths(resourceRoot).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (reusablePaths.Contains(PackageFiles.Resolve(resourceRoot, mapDefinitionPath)))
            throw new InvalidDataException("Map display and scenario inputs must use distinct paths.");
        var scenarioDocument = scenarioData.Describe(content.Scenario, content.Text);
        var overrides = (messageOverrides ?? []).ToHashSet(StringComparer.Ordinal);
        var privateMessages = content.Text.Messages.Where(p => sharedMessages is null || !sharedMessages.Messages.ContainsKey(p.Key) || overrides.Contains(p.Key))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        if (sharedMessages is not null)
        {
            var composed = ComposeMessages(sharedMessages.Messages, privateMessages, messageOverrides ?? []);
            if (JsonSerializer.Serialize(composed.OrderBy(p => p.Key, StringComparer.Ordinal), DataJsonOptions)
                != JsonSerializer.Serialize(content.Text.Messages.OrderBy(p => p.Key, StringComparer.Ordinal), DataJsonOptions))
                throw new InvalidDataException("Scenario differs from its shared message library; declare message overrides explicitly.");
        }
        else if (overrides.Count != 0) throw new InvalidDataException("Message overrides require a shared library.");
        var messageFiles = privateMessages.GroupBy(pair =>
            ValidateCategory(messageGroups?.GetValueOrDefault(pair.Key) ?? Category(pair.Key)), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => $"{ownPrefix}messages/{group.Key}.json", group => group.ToDictionary(pair => pair.Key, pair => pair.Value));
        var manifest = new ScenarioContentManifest(ScenarioContent.CurrentSchemaVersion, content.Textures,
            ownPrefix + "map.json", ownPrefix + "scenario.json", ownPrefix + "messages/text.json", messageFiles.Keys.ToArray(),
            sharedDisplay?.IllustrationsPath ?? ownPrefix + "illustrations.json")
            { Presentation = sharedDisplay?.PresentationPath ?? ownPrefix + "presentation.json", ResourceRoot = relativeRoot, Preview = content.Preview,
                OpeningMovie = content.Presentation.OpeningMovie, SharedText = sharedDisplay?.TextPath,
                SharedMessages = sharedMessages?.Path, MessageOverrides = overrides.Order(StringComparer.Ordinal).ToArray(),
                Locations = locations, Definitions = scenarioData.DefinitionsPath, OfficerDefaults = scenarioData.OfficersPath, Geography = scenarioData.GeographyPath };
        string manifestPath = Path.Combine(root, "content.json");
        string[] previousFiles = [];
        if (!batch.InMemory && File.Exists(manifestPath))
        {
            await using var previousStream = File.OpenRead(manifestPath);
            using var previous = await JsonDocument.ParseAsync(previousStream, cancellationToken: token);
            // Read only old file references for retirement, never old content as a runtime contract.
            // This also retires the monolithic messages.json when reconverting an older package.
            if (previous.RootElement.TryGetProperty("schemaVersion", out var version) && version.GetInt32() <= ScenarioContent.CurrentSchemaVersion)
            {
                List<string> paths = [];
                foreach (string field in new[] { "map", "scenario", "text", "messages" })
                {
                    if (!previous.RootElement.TryGetProperty(field, out var value)) continue;
                    if (value.ValueKind == JsonValueKind.String) paths.Add(value.GetString()!);
                    else if (field == "messages" && value.ValueKind == JsonValueKind.Array)
                        paths.AddRange(value.EnumerateArray().Select(item => item.GetString()!));
                }
                string oldRoot = previous.RootElement.TryGetProperty("resourceRoot", out var oldResourceRoot)
                    ? ResolveResourceRoot(root, oldResourceRoot.GetString()!) : root;
                foreach (string field in new[] { "illustrations", "presentation" })
                    if (previous.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
                        PackageFiles.Resolve(oldRoot, value.GetString()!) == Path.Combine(root, field + ".json"))
                        paths.Add(value.GetString()!);
                // Only canonical standalone inputs belong to this writer. Referenced
                // shared inputs can live beneath the same root and belong to their publisher.
                previousFiles = paths.Select(path => PackageFiles.Resolve(oldRoot, path))
                    .Append(Path.Combine(root, "map-definition.json"))
                    .Append(Path.Combine(root, "definitions.json"))
                    .Append(Path.Combine(root, "officer-defaults.json"))
                    .Append(Path.Combine(root, "geography.json"))
                    .Where(path => IsInside(root, path)).ToArray();
            }
        }
        HashSet<string> ownedPaths = new(StringComparer.OrdinalIgnoreCase);
        async Task Stage<T>(string name, T value, JsonSerializerOptions options)
        {
            string target = name == "content.json" ? manifestPath : PackageFiles.Resolve(resourceRoot, name);
            if (ownedPaths.Contains(target) ||
                sharedScenario is not null && reusablePaths.Contains(target))
                throw new InvalidDataException($"Scenario publication collides with another content file: {name}.");
            ownedPaths.Add(target);
            await batch.StageAsync(target, value, options, token);
        }
        if (sharedMap is null) await Stage(mapDefinitionPath, content.Map.Definition, DataJsonOptions);
        await Stage(manifest.Map, new ScenarioMapManifest(mapDefinitionPath, locations is null ? content.Map.Buildings : [])
        {
            GeographyInputHash = scenarioData.Geography.Military is null ? null :
                MapGeographyCompiler.InputHash(content.Map.Definition, scenarioData.Geography, scenarioDocument, scenarioData.Definitions)
        }, DataJsonOptions);
        if (sharedScenario is null)
        {
            await Stage(scenarioData.DefinitionsPath, scenarioData.Definitions, DataJsonOptions);
            await Stage(scenarioData.OfficersPath, scenarioData.Officers, DataJsonOptions);
            await Stage(scenarioData.GeographyPath, scenarioData.Geography, DataJsonOptions);
        }
        if (locations is null) await Stage(manifest.Scenario, scenarioDocument, DataJsonOptions);
        else await Stage(manifest.Scenario, SharedMapSites.StateOnly(scenarioDocument), DataJsonOptions);
        var ownedPeople = OfficerComposition.Profiles(scenarioDocument.Officers,
            [.. scenarioData.Officers.Officers, .. scenarioDocument.AdditionalOfficerDefaults]);
        var localEntries = SharedDisplayContent.StaticEntries(content.Text, ownedPeople);
        if (content.Preview is not null) localEntries.Remove(TextCatalog.ScenarioTitleKey);
        var people = new Dictionary<int, MessagePersonProfile>(content.Text.MessagePeople);
        var illustrations = new Dictionary<string, string>(content.IllustrationRoles);
        foreach (var person in ownedPeople)
        {
            people.Remove(person.Id);
            illustrations.Remove($"information-person-{person.Id}");
            illustrations.Remove($"catalog-person-{person.Id}");
        }
        if (sharedDisplay is not null)
        {
            sharedDisplay.ValidateBindings(content.Presentation, illustrations);
            sharedDisplay.RemoveInheritedEntries(localEntries, locations is not null);
        }
        if (sharedCommands is not null)
        {
            var commands = localEntries.Where(p => SharedCommandText.IsCommandKey(p.Key)).ToDictionary();
            SharedCommandText.Validate(commands);
            foreach (var (key, value) in sharedCommands.Entries)
                if (commands.TryGetValue(key, out var local) && local == value) localEntries.Remove(key);
        }
        await Stage(manifest.Text, new StaticTextContent(content.Text.SchemaVersion, localEntries)
            { SharedCommands = sharedCommands?.Path, MessagePeople = people, MessageTags = content.Text.MessageTags }, DataJsonOptions);
        foreach (var (path, messages) in messageFiles) await Stage(path, messages, MessageJsonOptions);
        if (sharedDisplay is null)
        {
            await Stage(manifest.Illustrations, illustrations, DataJsonOptions);
            await Stage(manifest.Presentation, content.Presentation, DataJsonOptions);
        }
        await Stage("content.json", manifest, PackageFiles.JsonOptions);
        token.ThrowIfCancellationRequested();
        batch.AfterCommit(() =>
        {
            File.Delete(Path.Combine(root, "preview.json"));
            var currentFiles = ownedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            currentFiles.Add(PackageFiles.Resolve(resourceRoot, mapDefinitionPath));
            currentFiles.Add(PackageFiles.Resolve(resourceRoot, manifest.Presentation));
            currentFiles.Add(PackageFiles.Resolve(resourceRoot, manifest.Illustrations));
            foreach (string path in new[] { scenarioData.DefinitionsPath, scenarioData.OfficersPath, scenarioData.GeographyPath })
                currentFiles.Add(PackageFiles.Resolve(resourceRoot, path));
            foreach (string obsolete in previousFiles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (currentFiles.Contains(obsolete)) continue;
                File.Delete(obsolete);
                string? directory = Path.GetDirectoryName(obsolete);
                while (directory is not null && IsInside(root, directory) && !directory.Equals(root, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                    directory = Path.GetDirectoryName(directory);
                }
            }
        });
        own?.Commit(token);
    }

    public static async Task<ScenarioInitialState> LoadScenarioAsync(string root, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var manifest = await ReadManifestAsync(root, token, player: player);
        if (PackageOverlay.Scenario(root, player) is { } readers)
            return await Task.Run(() => readers.Read(token).Scenario, token);
        return await ScenarioDataFiles.LoadScenarioAsync(ResolveResourceRoot(root, manifest.ResourceRoot), manifest, token, player);
    }

    public static string ResolveResourceRoot(string scenarioRoot, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException("Invalid resource root.");
        string root = Path.GetFullPath(Path.Combine(scenarioRoot, relative));
        if (!IsInside(root, Path.GetFullPath(scenarioRoot))) throw new InvalidDataException("Resource root must contain its scenario package.");
        return root;
    }

    private static bool IsInside(string root, string path) => path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string Category(string key)
    {
        string category = key.Contains('.') ? key[..key.IndexOf('.')] : "general";
        return ValidateCategory(category);
    }

    internal static string ValidateCategory(string category)
    {
        if (category is "text" or "library") throw new InvalidDataException($"Message category '{category}' is reserved.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(category, "^[a-z][a-z0-9-]*$"))
            throw new InvalidDataException($"Invalid message category: {category}.");
        return category;
    }

    public static Dictionary<string, MessageDefinition> ComposeMessages(IReadOnlyDictionary<string, MessageDefinition> shared,
        IReadOnlyDictionary<string, MessageDefinition> local, IReadOnlyCollection<string> overrides)
    {
        var declared = overrides.ToHashSet(StringComparer.Ordinal);
        if (declared.Count != overrides.Count || declared.Any(k => !shared.ContainsKey(k) || !local.ContainsKey(k)))
            throw new InvalidDataException("Invalid message override declaration.");
        Dictionary<string, MessageDefinition> result = new(shared, StringComparer.Ordinal);
        foreach (var (key, message) in local)
        {
            if (result.ContainsKey(key) && !declared.Contains(key))
                throw new InvalidDataException($"Private message collides with shared key without an explicit override: {key}.");
            result[key] = message;
        }
        MessageGraph.Validate(result);
        foreach (string key in result.Keys)
            if (!MessageGraph.ReferencesValid(key, result)) throw new InvalidDataException($"Invalid or cyclic message reference: {key}.");
        return result;
    }
}
