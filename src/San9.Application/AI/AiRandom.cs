using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed class AiRandom
{
    private readonly Func<int, int> _next;
    internal AiRandom(StableRandom stream) : this(maximum => (int)(stream.NextUInt64() % (ulong)maximum)) { }
    internal AiRandom(Func<int, int> next) => _next = next;
    internal int Next(int exclusiveMaximum)
    {
        if (exclusiveMaximum < 2) return 0;
        int value = _next(exclusiveMaximum);
        return value >= 0 && value < exclusiveMaximum ? value : throw new InvalidOperationException("Planning draw is outside its range.");
    }
    internal bool Percent(int chance) => Next(100) < chance;
}
