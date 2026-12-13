namespace San9.Core.Domain;

/// <summary>Publish all deterministic modifiers together, once, before creating sessions.</summary>
public static class RuleModifiers
{
    internal sealed record Rules(Func<CommanderCapacityInput, uint>[] CommanderCapacity, Func<RecruitCountInput, int>[] RecruitCount);
    private static Rules? _current;
    internal static Rules? Current => Volatile.Read(ref _current);

    public static void Freeze(IEnumerable<Func<CommanderCapacityInput, uint>> capacity,
        IEnumerable<Func<RecruitCountInput, int>> recruits)
    {
        var snapshot = new Rules(capacity.ToArray(), recruits.ToArray());
        if (snapshot.CommanderCapacity.Any(f => f is null) || snapshot.RecruitCount.Any(f => f is null))
            throw new ArgumentException("Invalid rule modifier.");
        if (Interlocked.CompareExchange(ref _current, snapshot, null) is not null)
            throw new InvalidOperationException("Rule modifiers have already been frozen.");
    }
}
