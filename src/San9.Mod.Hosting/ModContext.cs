using System.Text.Json;
using San9.Core.Domain;

namespace San9.Mod.Hosting;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModInitializerAttribute : Attribute;

internal sealed class ModRegistrations
{
    internal List<Func<CommanderCapacityInput, uint>> Capacity { get; } = [];
    internal List<Func<RecruitCountInput, int>> Recruits { get; } = [];
}

/// <summary>Registration is synchronous and ends as soon as the initializer returns.</summary>
public sealed class ModContext
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Action<string> _log;
    private readonly ModRegistrations? _rules;
    private ModRegistrations Rules => _rules ??
        throw new InvalidOperationException($"[{Id}] 声明了 affectsGameplay=false，不能注册玩法规则。");
    private bool _closed;

    internal ModContext(string id, string directory, JsonElement settings, Action<string> log,
        ModRegistrations? rules)
    {
        Id = id;
        Directory = directory;
        Settings = settings;
        _log = log;
        _rules = rules;
    }

    public string Id { get; }
    public string Directory { get; }
    public string GameBuild => LogicModHost.GameBuild;
    public JsonElement Settings { get; }
    public void Log(string message) => _log($"[{Id}] {message}");

    public void RegisterCommanderCapacity(Func<CommanderCapacityInput, uint> modify) =>
        Rules.Capacity.Add(Guard(modify, "指挥兵力"));

    public void RegisterRecruitCount(Func<RecruitCountInput, int> modify) =>
        Rules.Recruits.Add(Guard(modify, "征兵人数"));

    private Func<T, TResult> Guard<T, TResult>(Func<T, TResult> modify, string rule)
    {
        ArgumentNullException.ThrowIfNull(modify);
        if (_thread != Environment.CurrentManagedThreadId || _closed)
            throw new InvalidOperationException($"[{Id}] 只能在初始化期间同步登记{rule}规则。");
        string id = Id;
        return input =>
        {
            try { return modify(input); }
            catch (Exception ex) { throw new InvalidOperationException($"[{id}] {rule}规则失败：{ex.Message}", ex); }
        };
    }

    internal void Close() => _closed = true;
}
