using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>One trigger or one player entry. A question suspends the local sequence until its answer.</summary>
internal sealed class TrainingRolls(WorldMutation world, OfficerAbilities abilities = default, int index = 0)
{
    internal int Index { get; private set; } = index;
    internal OfficerAbilities Abilities { get; set; } = abilities;

    internal int Draw(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        int i = Index++;
        int value = TrainingStats.Get(Abilities, i % 4);
        ulong seed = StableRandom.DeriveSeed(world.Simulation.InitialSeed, FormattableString.Invariant(
            $"training:{world.Clock.DayNumber}:{i}:{limit}:{value}"));
        return (int)(new StableRandom(seed).NextUInt64() % (uint)limit);
    }

    internal bool Chance(int threshold) => Draw(100) < threshold;

    internal bool RepeatedChance(int threshold, int extra)
    {
        for (int i = 0; i < extra; i++) Draw(100);
        return Chance(threshold);
    }

    internal static int Running(WorldMutation world, string stream, int limit) =>
        (int)(world.NextRandom(stream) % (uint)limit);
}

internal static class TrainingStats
{
    // Training uses leadership first. OfficerAbilities has a different constructor order.
    internal static int Get(OfficerAbilities a, int index) => index switch
    {
        0 => a.Leadership, 1 => a.War, 2 => a.Intelligence, 3 => a.Politics,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static OfficerAbilities Set(OfficerAbilities a, int index, int value) => index switch
    {
        0 => a with { Leadership = value }, 1 => a with { War = value },
        2 => a with { Intelligence = value }, 3 => a with { Politics = value },
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static int Total(OfficerAbilities a) => a.War + a.Leadership + a.Intelligence + a.Politics;
    internal static int Distance(int a, int b) => Math.Min(50, EconomyMath.AffinityDistance(a, b));
    internal static bool BasicLesson(int index) => index is not (2 or 5 or 8 or 11 or 14 or 18 or 22 or 26 or 29 or 30);
}
