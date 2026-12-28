using System.IO.Compression;
using San9.Content.Packages;

namespace San9.Content.Mods;

public sealed partial class ModLibrary
{
    public InstalledMod Install(string archive)
    {
        string stage = Stage();
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remaining = 2L << 30;
            if (zip.Entries.Count > 50000) throw new InvalidDataException("压缩包条目过多。");
            foreach (var entry in zip.Entries)
            {
                string path = Relative(entry.FullName.TrimEnd('/'));
                if (!paths.Add(path) || entry.Length > remaining)
                    throw new InvalidDataException($"压缩包重复路径或解压大小超过 2 GiB：{path}");
                remaining -= entry.Length;
                if (entry.FullName.EndsWith('/')) continue;
                string destination = PackageFiles.Resolve(stage, path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination);
            }
            return Finish(Inspect(stage));
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    public void Export(InstalledMod mod, string archive)
    {
        string path = Path.GetFullPath(archive);
        var files = Files(mod.Directory).ToArray();
        WriteAtomically(path, temp =>
        {
            using var zip = ZipFile.Open(temp, ZipArchiveMode.Create);
            foreach (string file in files) zip.CreateEntryFromFile(PackageFiles.Resolve(mod.Directory, file), file);
        }, overwrite: false);
    }

    private string Stage()
    {
        string stage = Path.Combine(ModsRoot, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        return stage;
    }

    private InstalledMod Finish(InstalledMod staged)
    {
        string id = staged.Manifest.Id;
        string destination = Path.Combine(ModsRoot, id);
        if (Directory.Exists(destination) || Discover(new List<string>()).Any(m => m.Manifest.Id == id))
            throw new InvalidDataException($"模组 {id} 已安装。请先将原目录移出模组库。");
        Directory.Move(staged.Directory, destination);
        return staged with { Directory = destination };
    }

    public async Task<InstalledMod> PublishAsync(string baseRoot, ModPlan plan, ModManifest manifest,
        CancellationToken token = default)
    {
        if (manifest.Assembly is not null || manifest.UseHarmony)
            throw new InvalidDataException("编辑器导出只包含内容。代码插件请使用逻辑模组工程。");
        if (plan.Mods.Any(m => m.Manifest.Id == manifest.Id))
            throw new InvalidDataException("不能以已启用的模组为导出目标。");
        string stage = Stage();
        try
        {
            Write(Path.Combine(stage, "mod.json"), manifest with
            {
                Dependencies = [.. manifest.Dependencies.Union(plan.Mods.Select(m => m.Manifest.Id))]
            });
            var mod = Inspect(stage);
            // Release the authoring overlay before validating the published package.
            using (var source = await ComposeAsync(baseRoot, plan, CompositionMode.Publish, token))
            {
                var player = new PlayerContentPaths(source.ContentRoot, Workspace(plan.Profile));
                using (player.LockEdits())
                    await new WorkspacePublisher(player, stage, manifest.Id, token).WriteAsync();
            }

            var enabled = plan.Mods.Append(mod).ToArray();
            var ordered = Sort(enabled, enabled.Select(m => m.Manifest.Id).ToArray());
            using var check = await ComposeAsync(baseRoot, Describe(plan.Profile, plan.Snapshot, ordered), token);
            return Finish(mod);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
}
