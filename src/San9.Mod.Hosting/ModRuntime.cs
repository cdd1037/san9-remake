using San9.Application;
using San9.Content.Mods;

namespace San9.Mod.Hosting;

public sealed record ModRuntime(string? ContentRoot, string Workspace, ModIdentity[] Identities, ModPlan Plan,
    IReadOnlyList<string> Conflicts, string? BaseContentRoot) : IDisposable
{
    private ModComposition? Composition { get; init; }
    public void Dispose() => Composition?.Dispose();

    /// <summary>Validate the selected code and all content without executing plugins or keeping an overlay.</summary>
    public static async Task<string[]> CheckAsync(ModLibrary library, string contentRoot, ModPlan plan,
        CancellationToken token = default)
    {
        LogicModHost.Validate(plan.Mods);
        using var composition = await library.ComposeAsync(contentRoot, plan, token);
        return composition.Conflicts;
    }

    public static async Task<ModRuntime> StartAsync(string? contentRoot, string userRoot, string? profile,
        bool disabled, Action<string> log, CancellationToken token = default)
    {
        var library = new ModLibrary(userRoot);
        var plan = library.Resolve(profile, disabled);
        plan.RequireTrust();
        var composition = contentRoot is null ? null : await library.ComposeAsync(contentRoot, plan, token, validate: false);
        if (composition is null && plan.HasContent())
            throw new InvalidDataException("数据、剧本或资源模组需要内容目录。");
        try
        {
            var identities = plan.Gameplay.Select(m => new ModIdentity(m.Manifest.Id, m.Manifest.Version,
                plan.Fingerprints[m.Manifest.Id])).ToArray();
            var conflicts = composition?.Conflicts ?? [];
            foreach (var mod in plan.Mods) log($"已选模组 {mod.Manifest.Id} {mod.Manifest.Version}");
            foreach (var conflict in conflicts) log(conflict);
            token.ThrowIfCancellationRequested();
            LogicModHost.Initialize(plan.Mods, log, () => ModLibrary.VerifyPlugins(plan));
            return new(composition?.ContentRoot, library.Workspace(plan.Profile), identities, plan, conflicts, contentRoot)
                { Composition = composition };
        }
        catch
        {
            composition?.Dispose();
            throw;
        }
    }
}
