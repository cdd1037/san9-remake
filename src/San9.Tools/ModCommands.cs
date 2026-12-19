using San9.Content.Mods;
using San9.Mod.Hosting;

namespace San9.Tools;

internal static class ModCommands
{
    public const string Usage = """
        mods list --user-data-root DIR
        mods check|apply --user-data-root DIR --content-root DIR [--profile ID] [--enable ID,ID|-]
        mods apply 另可加 --trust-code true 以信任方案内所有待确认的插件
        mods publish --user-data-root DIR --content-root DIR [--profile ID] --id ID --name TEXT [--version 1.0.0]
        mods import --user-data-root DIR --file ZIP
        mods export --user-data-root DIR --id ID --file ZIP
        mods upgrade --user-data-root DIR --content-root DIR [--legacy-root DIR] [--id ID]
        """;

    public static async Task<int> RunAsync(string command, Dictionary<string, string> options)
    {
        string[] allowed = command switch
        {
            "list" => [],
            "apply" => ["--content-root", "--profile", "--enable", "--trust-code"],
            "check" => ["--content-root", "--profile", "--enable"],
            "publish" => ["--content-root", "--profile", "--id", "--name", "--version"],
            "import" => ["--file"],
            "export" => ["--id", "--file"],
            "upgrade" => ["--content-root", "--legacy-root", "--id"],
            _ => throw new ArgumentException(Usage)
        };
        foreach (var (key, value) in options)
            if (key != "--user-data-root" && !allowed.Contains(key) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"无效参数 {key}。\n{Usage}");
        string Required(string key) => options.GetValueOrDefault(key) ?? throw new ArgumentException($"缺少 {key}。\n{Usage}");
        var library = new ModLibrary(Required("--user-data-root"));
        string ContentRoot()
        {
            string path = Required("--content-root");
            if (!File.Exists(Path.Combine(path, "catalog.json")))
                throw new InvalidDataException($"基础内容目录缺少 catalog.json：{path}");
            return path;
        }
        static void Installed(InstalledMod mod) =>
            Console.WriteLine($"已安装 {mod.Manifest.Id} {mod.Manifest.Version}，目录为 {mod.Directory}。");
        string? profile = options.GetValueOrDefault("--profile");
        switch (command)
        {
            case "list":
                var errors = new List<string>();
                var config = library.LoadProfiles();
                Console.WriteLine($"当前方案 {config.Active}");
                foreach (var (name, value) in config.Profiles)
                    Console.WriteLine($"  {name}  {string.Join(", ", value.Enabled)}");
                foreach (var mod in library.Discover(errors))
                {
                    var m = mod.Manifest;
                    Console.WriteLine($"{m.Id}  {m.Version}  {m.Name}  {m.Type}{(m.Assembly is null ? "" : "  含代码")}");
                }
                foreach (string error in errors) Console.Error.WriteLine(error);
                return errors.Count == 0 ? 0 : 1;
            case "import":
                Installed(library.Install(Required("--file")));
                break;
            case "export":
                string id = Required("--id"), file = Required("--file");
                var matches = library.Discover(new List<string>()).Where(m => m.Manifest.Id == id).ToArray();
                if (matches.Length != 1) throw new InvalidDataException($"找不到模组 {id} 或存在重复版本。");
                library.Export(matches[0], file);
                Console.WriteLine($"已导出 {id} 至 {Path.GetFullPath(file)}。");
                break;
            case "upgrade":
                Installed(await library.UpgradeAsync(ContentRoot(), options.GetValueOrDefault("--legacy-root", library.Root),
                    options.GetValueOrDefault("--id", "local.legacy")));
                break;
            case "publish":
                Installed(await library.PublishAsync(ContentRoot(), library.Resolve(profile),
                    new(Required("--id"), Required("--name"), options.GetValueOrDefault("--version", "1.0.0"))));
                break;
            case "check" or "apply":
                bool trust = options.GetValueOrDefault("--trust-code", "false") switch
                {
                    "true" => true,
                    "false" => false,
                    _ => throw new ArgumentException("--trust-code 只接受 true 或 false。")
                };
                var plan = SelectPlan(library, profile, options.GetValueOrDefault("--enable"));
                Console.WriteLine($"方案 {plan.Profile} 共 {plan.Mods.Length} 个模组，按以下顺序加载");
                foreach (var mod in plan.Mods)
                {
                    var m = mod.Manifest;
                    Console.WriteLine($"  {m.Id}  {m.Version}  {m.Name}");
                    if (m.Assembly is not null)
                        Console.WriteLine($"    代码{(plan.Untrusted.Contains(m.Id) ? "待确认" : "已信任")}  {plan.PluginFingerprints[m.Id]}");
                }
                LogicModHost.Validate(plan.Mods);
                using (var result = await library.ComposeAsync(ContentRoot(), plan))
                {
                    foreach (string conflict in result.Conflicts) Console.WriteLine($"覆盖提示  {conflict}");
                    Console.WriteLine("模组组合校验通过。");
                }
                if (command == "apply")
                {
                    library.SaveProfile(plan, trust);
                    Console.WriteLine($"已启用方案 {plan.Profile}。");
                }
                break;
        }
        return 0;
    }

    private static ModPlan SelectPlan(ModLibrary library, string? profile, string? enable)
    {
        if (enable is null) return library.Resolve(profile);
        var config = library.LoadProfiles();
        string name = profile ?? config.Active;
        var previous = config.Profiles.GetValueOrDefault(name) ?? new ModProfile([]);
        string[] ids = enable == "-" ? [] : enable.Split(',', StringSplitOptions.TrimEntries);
        foreach (string id in ids) ModLibrary.CheckId(id);
        return library.Plan(name, previous with { Enabled = ids });
    }
}
