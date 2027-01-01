using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using HarmonyLib;
using San9.Application;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Core.Domain;

namespace San9.Mod.Hosting;

/// <summary>Loads already approved packages in the order selected by the shared mod resolver.</summary>
public static class LogicModHost
{
    public const int HostApiVersion = 1;
    public static string GameBuild => $"{SessionProtocol.RulesVersion}-mod{HostApiVersion}";
    public static string HarmonyVersion => SharedHarmony.Library.GetName().Version!.ToString();

    private static readonly AssemblyLoadContext Game = AssemblyLoadContext.GetLoadContext(typeof(LogicModHost).Assembly)!;
    private static int _started;
    private sealed record Image(string Name, byte[] Bytes);
    private sealed record Plugin(InstalledMod Mod, JsonElement Settings, Image Entry, Image[] Dependencies);

    // Godot exports isolate the game, but MonoMod's generated IL proxy resolves 0Harmony in Default.
    // Keep plugin attributes and patch execution there too, while sharing the running game's types.
    private sealed class PluginContext() : AssemblyLoadContext("San9.Mods")
    {
        protected override Assembly Load(AssemblyName name) =>
            string.Equals(name.Name, "0Harmony", StringComparison.OrdinalIgnoreCase)
                ? SharedHarmony.Library : Game.LoadFromAssemblyName(name);
    }

    private static class SharedHarmony
    {
        internal static readonly Assembly Library = Load();

        private static Assembly Load()
        {
            // Godot 编辑器从内存加载游戏程序集，Location 为空，运行库位于应用基目录。
            string directory = Path.GetDirectoryName(typeof(LogicModHost).Assembly.Location) ?? AppContext.BaseDirectory;
            string path = Path.Combine(directory, "0Harmony.dll");
            if (File.Exists(path)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            return AssemblyLoadContext.Default.LoadFromAssemblyName(new("0Harmony"));
        }
    }

    /// <summary>Check metadata and configuration without loading executable code.</summary>
    public static void Validate(IReadOnlyList<InstalledMod> mods) => PrepareAll(mods);

    private static Plugin[] PrepareAll(IReadOnlyList<InstalledMod> mods)
    {
        var logic = mods.Where(m => m.Manifest.Assembly is not null || m.Manifest.UseHarmony).ToArray();
        if (logic.Length == 0) return [];

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "San9.Core", "San9.Content", "San9.Rendering", "San9.Application", "San9.Mod.Hosting",
            "San9.Headless", "San9.Client.Godot", "GodotSharp", "0Harmony"
        };
        foreach (var assembly in Game.Assemblies.Concat(AssemblyLoadContext.Default.Assemblies))
            if (!assembly.IsDynamic && assembly.Location.Length != 0)
                names.Add(assembly.GetName().Name!);
        return logic.Select(m => Checked(m, () => Prepare(m, names))).ToArray();
    }

    public static void Initialize(IReadOnlyList<InstalledMod> mods, Action<string> log, Action? verifyTrust = null)
    {
        if (Volatile.Read(ref _started) != 0) throw RestartRequired();
        var plugins = PrepareAll(mods);
        if (plugins.Length == 0) return;
        verifyTrust?.Invoke();
        if (Interlocked.Exchange(ref _started, 1) != 0) throw RestartRequired();

        // No retry after loading starts. A module initializer or patch may have already run.
        log($"逻辑 Mod · {GameBuild}");
        var loader = Game == AssemblyLoadContext.Default ? Game : new PluginContext();
        Assembly Load(Image image)
        {
            using var stream = new MemoryStream(image.Bytes, writable: false);
            return loader.LoadFromStream(stream);
        }

        // Plugins can reference each other. Load all images before resolving any references,
        // then bind all entry points before calling the first initializer.
        var loaded = plugins.Select(p => Checked(p.Mod, () =>
        {
            var dependencies = p.Dependencies.Select(Load).ToArray();
            return (Plugin: p, Entry: Load(p.Entry), Dependencies: dependencies);
        })).ToArray();
        var ready = loaded.Select(item => Checked(item.Plugin.Mod, () =>
        {
            foreach (var assembly in item.Dependencies.Append(item.Entry))
                foreach (var reference in assembly.GetReferencedAssemblies())
                    loader.LoadFromAssemblyName(reference);
            return (item.Plugin, item.Entry, Initialize: FindInitializer(item.Plugin.Mod, item.Entry));
        })).ToArray();

        var rules = new ModRegistrations();
        foreach (var (plugin, entry, initialize) in ready)
        {
            var manifest = plugin.Mod.Manifest;
            var context = new ModContext(manifest.Id, plugin.Mod.Directory, plugin.Settings, log,
                manifest.AffectsGameplay == false ? null : rules);
            Checked(plugin.Mod, () =>
            {
                context.Log($"初始化 {manifest.Version} · {plugin.Entry.Name}");
                try { initialize?.Invoke(context); }
                finally { context.Close(); }
                if (manifest.UseHarmony) ApplyHarmony(context, entry);
                context.Log("初始化完成");
                return true;
            });
        }
        RuleModifiers.Freeze(rules.Capacity, rules.Recruits);
    }

    private static void ApplyHarmony(ModContext context, Assembly entry)
    {
        context.Log($"启用 Harmony {HarmonyVersion}");
        // A direct call from this assembly would bind Harmony through Godot's isolated loader.
        var type = SharedHarmony.Library.GetType("HarmonyLib.Harmony", throwOnError: true)!;
        var harmony = Activator.CreateInstance(type, context.Id)!;
        var patchAll = type.GetMethod(nameof(Harmony.PatchAll), [typeof(Assembly)])!.CreateDelegate<Action<Assembly>>(harmony);
        var targets = type.GetMethod(nameof(Harmony.GetPatchedMethods), Type.EmptyTypes)!
            .CreateDelegate<Func<IEnumerable<MethodBase>>>(harmony);
        patchAll(entry);
        foreach (var target in targets())
            context.Log($"Harmony · {target.DeclaringType?.FullName}.{target.Name}");
    }

    private static InvalidOperationException RestartRequired() =>
        new("当前进程已开始加载逻辑 Mod，切换或重试须重新启动。可用 --no-mods 启动。");

    private static T Checked<T>(InstalledMod mod, Func<T> step)
    {
        try { return step(); }
        catch (Exception ex)
        {
            string reason = ex is ReflectionTypeLoadException load
                ? string.Join("、", load.LoaderExceptions.Select(e => e?.Message).Distinct()) : ex.Message;
            throw new InvalidDataException($"逻辑 Mod [{mod.Manifest.Id}] 加载失败：{reason}。可用 --no-mods 重新启动。", ex);
        }
    }

    private static Plugin Prepare(InstalledMod mod, HashSet<string> names)
    {
        var manifest = mod.Manifest;
        if (manifest.HostApiVersion != HostApiVersion)
            throw new InvalidDataException($"插件要求宿主接口 v{manifest.HostApiVersion}，当前为 v{HostApiVersion}");
        if (manifest.UseHarmony && manifest.SupportedGameBuilds.Length > 0 &&
            !manifest.SupportedGameBuilds.Contains(GameBuild, StringComparer.Ordinal))
            throw new InvalidDataException($"Harmony 插件不支持当前构建 {GameBuild}");
        if (manifest.Assembly is not string entry || !entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请在 assembly 中指定托管插件 DLL");
        string entryPath = Resolve(mod.Directory, entry);
        var main = ReadImage(entryPath, names);
        string folder = Resolve(mod.Directory, "dependencies");
        var dependencies = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                !p.Equals(entryPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).Select(p => ReadImage(Resolve(folder, Path.GetFileName(p)), names)).ToArray()
            : [];
        string path = Resolve(mod.Directory, "settings.json");
        var settings = JsonSerializer.Deserialize<JsonElement>(File.Exists(path) ? File.ReadAllText(path, System.Text.Encoding.UTF8) : "{}");
        if (settings.ValueKind != JsonValueKind.Object) throw new InvalidDataException("settings.json 必须是 JSON 对象");
        if (mod.Settings.Count > 0)
        {
            var merged = settings.Deserialize<Dictionary<string, JsonElement>>()!;
            foreach (var (key, value) in mod.Settings) merged[key] = value;
            settings = JsonSerializer.SerializeToElement(merged);
        }
        return new(mod, settings, main, dependencies);
    }

    private static string Resolve(string root, string relative)
    {
        string path = PackageFiles.Resolve(root, relative);
        for (string? current = path; current is not null && !Path.GetRelativePath(root, current).Equals(".", StringComparison.Ordinal);
             current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"插件路径不能包含链接：{relative}");
        return path;
    }

    private static Image ReadImage(string path, HashSet<string> names)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        var reader = pe.GetMetadataReader();
        string name = reader.GetString(reader.GetAssemblyDefinition().Name);
        if (!names.Add(name)) throw new InvalidDataException($"程序集名称冲突：{name}");
        return new(name, bytes);
    }

    private static Action<ModContext>? FindInitializer(InstalledMod mod, Assembly assembly)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Instance |
                                   BindingFlags.Public | BindingFlags.NonPublic;
        var methods = assembly.GetTypes().SelectMany(type => type.GetMethods(flags))
            .Where(m => m.IsDefined(typeof(ModInitializerAttribute), false)).ToArray();
        if (methods.Length == 0 && mod.Manifest.UseHarmony) return null;
        if (methods.Length != 1 || !methods[0].IsStatic || methods[0].ContainsGenericParameters ||
            methods[0].ReturnType != typeof(void) || methods[0].IsDefined(typeof(AsyncStateMachineAttribute), false) ||
            methods[0].GetParameters() is not [{ ParameterType: var type }] || type != typeof(ModContext))
            throw new InvalidDataException("需要唯一的 [ModInitializer] 同步入口 static void Initialize(ModContext context)");
        return methods[0].CreateDelegate<Action<ModContext>>();
    }
}
