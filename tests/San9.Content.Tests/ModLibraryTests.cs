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
        var art = Create(Manifest("art"), ("files/shared/textures/mod-assets/art/treasure-illustrations/illustrations.json", "{}"),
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
        Assert.Empty(_library.Plan("cosmetic", new(["art", "atlas"])).Gameplay);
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
        string profile = Path.Combine(_library.Root, "mod-profiles.json");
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
