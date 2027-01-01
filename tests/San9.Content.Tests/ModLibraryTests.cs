using System.IO.Compression;
using System.Text.Json;
using San9.Content.Mods;
using San9.Content.Packages;

namespace San9.Content.Tests;

public sealed class ModLibraryTests : IDisposable
{
    private readonly ModLibrary _library = new(Directory.CreateTempSubdirectory("san9-mods-").FullName);
    public void Dispose() => Directory.Delete(_library.Root, true);

    private static ModManifest Manifest(string id) => new(id, "测试模组 " + id, "1.0.0");

    private const string Schema = """
        {
          "bonus":{"label":"兵力","type":"int","min":0,"max":10000,"step":500,"default":2000},
          "rate":{"label":"倍率","type":"number","min":0.1,"max":2.1,"step":0.2,"default":1.1},
          "speed":{"label":"速度","type":"percent","min":50,"max":200,"default":100},
          "mode":{"label":"模式","type":"choice","options":["常规","困难"],"default":"常规"},
          "duel":{"label":"单挑","type":"bool","default":true},
          "name":{"label":"名称","type":"text","maxLength":3,"default":"汉"}
        }
        """;

    [Fact]
    public void DraftAndCheckedProfileDiscardDefaultValuesWithoutMutatingEachOther()
    {
        var mod = Create(Manifest("rules"), ("patches.json", "{}"), ("settings.schema.json", Schema));
        var draft = new ModProfile(["rules"]);
        ModSettings.SetOverride(draft.Settings, mod, "bonus", JsonElement.Parse("3500"));
        draft.Settings["rules"]["rate"] = JsonElement.Parse("1.10");
        var plan = _library.Plan("play", draft);
        Assert.Equal(2, draft.Settings["rules"].Count);
        ModSettings.SetOverride(draft.Settings, mod, "bonus", JsonElement.Parse("2000"));
        ModSettings.SetOverride(draft.Settings, mod, "rate", JsonElement.Parse("1.1"));
        Assert.Empty(draft.Settings);
        _library.SaveProfile(plan);
        var saved = Assert.Single(_library.LoadProfiles().Profiles["play"].Settings["rules"]);
        Assert.Equal("bonus", saved.Key);
        Assert.Equal(3500, saved.Value.GetInt32());
    }

    [Fact]
    public void SavingPreferencesChecksDependenciesAndTrustWithoutReadingDataPatches()
    {
        Create(Manifest("data"), ("patches.json", "{bad json"), ("settings.schema.json", Schema));
        var plugin = Create(Manifest("logic") with { Assembly = "entry.dll", Dependencies = ["data"] }, ("entry.dll", "v1"));
        var choice = new ModProfile(["logic"]);
        choice.Settings["data"] = new() { ["speed"] = JsonElement.Parse("500") };
        Assert.Throws<InvalidDataException>(() => _library.PrepareSave("play", choice));
        choice.Settings["data"]["speed"] = JsonElement.Parse("125");
        var selection = _library.PrepareSave("play", choice);
        Assert.Equal("logic", Assert.Single(selection.Untrusted));
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(selection));
        File.WriteAllText(Path.Combine(plugin.Directory, "entry.dll"), "v2");
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(selection, trust: true));
        _library.SaveProfile(_library.PrepareSave("play", choice), trust: true);
        var saved = _library.LoadProfiles().Profiles["play"];
        Assert.Equal(["data", "logic"], saved.Enabled);
        Assert.Equal(125, saved.Settings["data"]["speed"].GetInt32());
        Assert.Empty(_library.PrepareSave("play", saved).Untrusted);
        Assert.Throws<InvalidDataException>(() => _library.Resolve());
    }

    [Fact]
    public void PlayerChoicesAreIsolatedAndDoNotChangeTrustOrTheExportedPackage()
    {
        var mod = Create(Manifest("logic") with { Assembly = "entry.dll" },
            ("entry.dll", "entry"), ("settings.schema.json", Schema));
        var original = _library.Plan("one", new(["logic"]));
        _library.SaveProfile(original, trust: true);
        var profile = _library.LoadProfiles().Profiles["one"];
        profile.Settings["logic"] = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"mode":"困难","bonus":3500,"rate":1.30,"duel":false,"speed":125,"name":"北军"}""")!;
        var changed = _library.Plan("one", profile);
        Assert.Empty(changed.Untrusted);
        Assert.NotEqual(original.Fingerprints["logic"], changed.Fingerprints["logic"]);
        Assert.Equal(original.PluginFingerprints, changed.PluginFingerprints);
        profile.Settings.Clear();
        _library.SaveProfile(changed);
        var saved = _library.LoadProfiles().Profiles["one"];
        _library.SaveProfile(_library.Plan("one", saved with { Enabled = [] }));
        var disabled = _library.LoadProfiles().Profiles["one"];
        Assert.Equal(3500, disabled.Settings["logic"]["bonus"].GetInt32());
        var second = _library.Plan("two", disabled with { Enabled = ["logic"] });
        Assert.Equal(changed.Fingerprints, second.Fingerprints);
        Assert.Single(second.Untrusted);
        _library.SaveProfile(second, trust: true);
        var restored = _library.Plan("two", _library.LoadProfiles().Profiles["two"] with { Settings = [] });
        _library.SaveProfile(restored);
        Assert.Equal(original.Fingerprints, _library.Resolve("two").Fingerprints);
        Assert.Equal(2000, _library.Resolve("two").Mods.Single().Settings["bonus"].GetInt32());
        Assert.Empty(_library.LoadProfiles().Profiles["two"].Settings);
        Assert.Equal(6, _library.LoadProfiles().Profiles["one"].Settings["logic"].Count);

        string zip = Path.Combine(_library.Root, "logic.zip");
        _library.Export(mod, zip);
        var target = new ModLibrary(Path.Combine(_library.Root, "other"));
        target.Install(zip);
        Assert.Equal(original.Fingerprints, target.Plan("one", new(["logic"])).Fingerprints);
        File.AppendAllText(Path.Combine(mod.Directory, "settings.schema.json"), " ");
        Assert.Single(_library.Resolve("two").Untrusted);
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(restored));
    }

    [Theory]
    [InlineData("bonus", "2100")]
    [InlineData("bonus", "10001")]
    [InlineData("rate", "1.2")]
    [InlineData("rate", "0")]
    [InlineData("speed", "201")]
    [InlineData("mode", "\"未知\"")]
    [InlineData("duel", "1")]
    [InlineData("name", "\"一二三四\"")]
    [InlineData("name", "null")]
    [InlineData("private", "1")]
    public void BadSettingsOnAutoEnabledDependencyFailBeforeSaving(string key, string json)
    {
        Create(Manifest("rules"), ("settings.schema.json", Schema));
        Create(Manifest("other") with { Dependencies = ["rules"] });
        var profile = new ModProfile(["other"]);
        profile.Settings["rules"] = new() { [key] = JsonSerializer.Deserialize<JsonElement>(json) };
        var error = Assert.Throws<InvalidDataException>(() => _library.Plan("test", profile));
        Assert.Contains(key, error.Message);
        Assert.Contains("rules", error.Message);
        Assert.Empty(_library.Resolve().Mods);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"bonus":{"type":"number","label":"数值","default":1,"min":0,"max":10,"step":0}}""")]
    [InlineData("""{"bonus":{"type":"int","label":"数值","default":2.5,"min":0,"max":10}}""")]
    [InlineData("""{"bonus":{"type":"choice","label":"选项","default":"a","options":["a","a"]}}""")]
    [InlineData("""{"bonus":{"type":"bool","label":"开关","default":false,"unknown":1}}""")]
    [InlineData("""{"a":{"type":"bool","label":"甲","default":true},"a":{"type":"bool","label":"乙","default":true}}""")]
    public void InvalidSchemaIsRejectedAtInspection(string schema)
    {
        var error = Assert.Throws<InvalidDataException>(() => Create(Manifest("bad"), ("settings.schema.json", schema)));
        Assert.Contains("settings.schema.json", error.Message);
    }

    private InstalledMod Create(ModManifest manifest, params (string Path, string Content)[] files)
    {
        string directory = Path.Combine(_library.ModsRoot, manifest.Id);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "mod.json"), JsonSerializer.SerializeToUtf8Bytes(manifest, PackageFiles.JsonOptions));
        foreach (var (path, content) in files)
        {
            string file = PackageFiles.Resolve(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
        return ModLibrary.Inspect(directory);
    }

    [Fact]
    public void OrderedProfileIncludesTransitiveDependenciesAndHonorsOptionalConstraintsOnlyWhenEnabled()
    {
        Create(Manifest("total") with { Type = "total" });
        Create(Manifest("base"));
        Create(Manifest("feature") with { Dependencies = ["base"] });
        Create(Manifest("optional"));
        Create(Manifest("last") with { Dependencies = ["feature"], LoadAfter = ["optional", "absent"] });
        Create(Manifest("other"));
        var plan = _library.Plan("campaign", new(["other", "last", "optional", "total"]));
        string[] expected = ["total", "other", "base", "feature", "optional", "last"];
        Assert.Equal(expected, plan.Mods.Select(m => m.Manifest.Id));
        _library.SaveProfile(plan);
        Assert.Equal(expected, _library.Resolve().Mods.Select(m => m.Manifest.Id));
        Assert.Equal("campaign", _library.LoadProfiles().Active);
        Assert.Empty(_library.Resolve("default").Mods);
        Assert.NotEqual(_library.Workspace("campaign"), _library.Workspace("default"));
        Assert.Equal(["base", "feature", "last"], _library.Plan("solo", new(["last"])).Mods.Select(m => m.Manifest.Id));
    }

    [Fact]
    public void MissingCyclicDuplicateAndIncompatibleSelectionsAreRejected()
    {
        var first = Manifest("first");
        var second = Manifest("second");
        static void Reject(string[] enabled, params ModManifest[] manifests) =>
            Assert.Throws<InvalidDataException>(() => ModLibrary.Sort(manifests.Select(m => new InstalledMod(m.Id, m)), enabled));

        Reject(["missing"], first);
        Reject(["first"], first with { Dependencies = ["missing"] });
        Reject(["first"], first with { Dependencies = ["second"] }, second with { Dependencies = ["first"] });
        Reject(["first", "second"], first with { LoadAfter = ["second"] }, second with { LoadAfter = ["first"] });
        Reject(["first"], first with { Dependencies = ["second"] }, second with { Conflicts = ["first"] });
        Reject(["first", "second"], first with { Type = "total" }, second with { Type = "total" });
        Reject(["first", "first"], first);
        Reject(["first"], first, first with { Version = "2" });
    }

    [Fact]
    public void AssetOnlyChangesInvalidateCompositionWithoutChangingGameplayIdentity()
    {
        var art = Create(Manifest("art"), ("files/shared/textures/mod-assets/art/gallery/illustrations.json", "{}"),
            ("files/music/sample.ogg", "music"));
        var data = Create(Manifest("rules"), ("patches.json", "{}"), ("files/shared/textures/picture.png", "before"));
        var profile = new ModProfile(["art", "rules"]);
        var original = _library.Plan("demo", profile);
        Assert.Equal("rules", Assert.Single(original.Gameplay).Manifest.Id);
        File.WriteAllText(Path.Combine(data.Directory, "files", "shared", "textures", "picture.png"), "after");
        File.WriteAllText(Path.Combine(art.Directory, "files", "music", "sample.ogg"), "new");
        var updated = _library.Plan("demo", profile);
        Assert.Equal(original.Fingerprints, updated.Fingerprints);
        Assert.NotEqual(original.ContentHash, updated.ContentHash);
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(original));
        File.WriteAllText(Path.Combine(data.Directory, "patches.json"), """{"shared/definitions.json":[]}""");
        Assert.NotEqual(updated.Fingerprints["rules"], _library.Plan("demo", profile).Fingerprints["rules"]);
        Create(Manifest("atlas"), ("patches.json", """{"shared/textures/textures.json":[]}"""));
        Create(Manifest("empty") with { AffectsGameplay = false }, ("patches.json", "{}"));
        Assert.Empty(_library.Plan("cosmetic", new(["art", "atlas", "empty"])).Gameplay);
    }

    [Fact]
    public void PresentationPluginsKeepTrustChecksAndDoNotHideGameplayDependencies()
    {
        var rules = Create(Manifest("rules") with { AffectsGameplay = true }, ("files/music/test.ogg", "audio"));
        var ui = Create(Manifest("ui") with
        {
            Assembly = "ui.dll", UseHarmony = true, AffectsGameplay = false, Dependencies = ["rules"]
        }, ("ui.dll", "v1"), ("settings.schema.json", Schema),
            ("patches.json", """{"shared/textures/textures.json":[]}"""));
        var basic = _library.Plan("test", new(["rules"]));
        var plan = _library.Plan("test", new(["ui"]));
        Assert.Equal(basic.Fingerprints, plan.Fingerprints);
        Assert.Equal("rules", Assert.Single(plan.Gameplay).Manifest.Id);
        Assert.Throws<InvalidDataException>(plan.RequireTrust);
        _library.SaveProfile(plan, trust: true);
        var profile = _library.LoadProfiles().Profiles["test"];
        ModSettings.SetOverride(profile.Settings, ui, "speed", JsonElement.Parse("120"));
        var changed = _library.Plan("test", profile);
        changed.RequireTrust();
        Assert.Equal(basic.Fingerprints, changed.Fingerprints);
        Assert.NotEqual(plan.ContentHash, changed.ContentHash);
        File.WriteAllText(Path.Combine(ui.Directory, "ui.dll"), "v2");
        Assert.Throws<InvalidDataException>(() => ModLibrary.VerifyInputs(changed));
        Assert.Throws<InvalidDataException>(_library.Resolve().RequireTrust);
        File.WriteAllText(Path.Combine(rules.Directory, "files/music/test.ogg"), "updated");
        Assert.NotEqual(basic.Fingerprints["rules"], _library.Resolve().Fingerprints["rules"]);
    }

    [Theory]
    [InlineData("files/shared/definitions.json", "{}")]
    [InlineData("patches.json", "{\"shared/definitions.json\":[]}")]
    public void PresentationDeclarationRejectsGameplayData(string path, string content)
    {
        Create(Manifest("ui") with { AffectsGameplay = false }, (path, content));
        var error = Assert.Throws<InvalidDataException>(() => _library.Plan("test", new(["ui"])));
        Assert.Contains("affectsGameplay", error.Message);
        Assert.Contains(path, error.Message);
    }

    [Theory]
    [InlineData("entry.dll")]
    [InlineData("dependencies/helper.dll")]
    [InlineData("settings.json")]
    public void LogicTrustIsSpecificToTheProfileAndExactPluginFiles(string changedFile)
    {
        var plugin = Create(Manifest("logic") with { Assembly = "entry.dll", UseHarmony = true },
            ("entry.dll", "entry"), ("dependencies/helper.dll", "helper"), ("settings.json", "{}"));
        var plan = _library.Plan("test", new(["logic"]));
        Assert.Equal("logic", Assert.Single(plan.Untrusted));
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(plan));
        Assert.Empty(_library.Resolve().Mods);
        _library.SaveProfile(plan, trust: true);
        Assert.Empty(_library.Resolve().Untrusted);
        Assert.Equal("logic", Assert.Single(_library.Plan("other", new(["logic"])).Untrusted));
        File.WriteAllText(Path.Combine(plugin.Directory, changedFile), "changed");
        var changed = _library.Resolve();
        Assert.NotEqual(plan.Fingerprints["logic"], changed.Fingerprints["logic"]);
        Assert.Throws<InvalidDataException>(changed.RequireTrust);
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(plan, trust: true));
    }

    [Fact]
    public void SafeModeSkipsBrokenProfilesAndDoesNotReplaceThem()
    {
        string profile = Path.Combine(_library.Root, "shared", "mod-profiles.json");
        Directory.CreateDirectory(_library.SharedRoot);
        File.WriteAllText(profile, "{");
        Assert.Throws<InvalidDataException>(() => _library.Resolve());
        var safe = _library.Resolve(disabled: true);
        Assert.Empty(safe.Mods);
        Assert.Empty(safe.Fingerprints);
        Assert.Throws<InvalidDataException>(() => _library.SaveProfile(safe));
        Assert.Equal("{", File.ReadAllText(profile));
        string backup = _library.BackupInvalidProfiles();
        Assert.Equal("{", File.ReadAllText(backup));
        _library.SaveProfile(_library.Resolve());
        Assert.Throws<InvalidOperationException>(() => _library.BackupInvalidProfiles());
        Assert.Equal("default", _library.LoadProfiles().Active);
    }

    [Theory]
    [InlineData("PATCHES.json")]
    [InlineData("Files/image.png")]
    public void ReservedFileNamesAreCaseSensitiveEvenOnWindows(string file)
    {
        Assert.Throws<InvalidDataException>(() => Create(Manifest("upper"), (file, "{}")));
    }

    [Fact]
    public void DiscoveryReportsMalformedPackagesWithoutHidingHealthyPackages()
    {
        Create(Manifest("healthy"));
        Assert.Throws<InvalidDataException>(() => Create(Manifest("old") with { FormatVersion = 0 }));
        Assert.Throws<InvalidDataException>(() => Create(Manifest("metadata") with { UseHarmony = true }));
        Assert.Throws<InvalidDataException>(() => Create(Manifest("missing") with { Assembly = "library.dll" }));
        Assert.Throws<InvalidDataException>(() => Create(Manifest("bad-path") with { Assembly = "../entry.dll" }));
        Assert.Throws<InvalidDataException>(() => _library.Workspace("../another"));
        var errors = new List<string>();
        Assert.Equal("healthy", Assert.Single(_library.Discover(errors)).Manifest.Id);
        Assert.Equal(4, errors.Count);
        Assert.Throws<InvalidDataException>(() => _library.Plan("broken", new(["missing"])));
        Assert.Equal("healthy", Assert.Single(_library.Plan("normal", new(["healthy"])).Mods).Manifest.Id);
    }

    [Fact]
    public void ZipRoundTripPreservesAllFilesAndWillNotReplaceAnInstalledPackage()
    {
        var mod = Create(Manifest("demo.author"), ("files/shared/subfolder/banner.png", "test"), ("patches.json", "{}"));
        string archive = Path.Combine(_library.Root, "example.zip");
        _library.Export(mod, archive);
        var target = new ModLibrary(Path.Combine(_library.Root, "other-user"));
        var installed = target.Install(archive);
        Assert.Equal(mod.Manifest.Id, installed.Manifest.Id);
        var choice = new ModProfile([installed.Manifest.Id]);
        Assert.Equal(_library.Plan("test", choice).ContentHash, target.Plan("test", choice).ContentHash);
        Assert.Empty(target.Resolve().Mods);
        Assert.Throws<InvalidDataException>(() => target.Install(archive));
        Assert.Single(target.Discover());
        Assert.Single(Directory.GetDirectories(target.ModsRoot));
    }

    [Theory]
    [InlineData("../unsafe.txt")]
    [InlineData("files/../unsafe.txt")]
    [InlineData(@"files\unsafe.txt")]
    [InlineData("/unsafe.txt")]
    [InlineData("C:/unsafe.txt")]
    [InlineData("files//unsafe.txt")]
    [InlineData("MOD.JSON")]
    public void ZipInstallRejectsInvalidPathsAndCaseAliasesWithoutPublishingPartialResults(string invalid)
    {
        string archive = Path.Combine(_library.Root, "invalid.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry("mod.json").Open())
                JsonSerializer.Serialize(stream, Manifest("demo"), PackageFiles.JsonOptions);
            zip.CreateEntry(invalid);
        }
        Assert.Throws<InvalidDataException>(() => _library.Install(archive));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_library.ModsRoot));
    }
}
