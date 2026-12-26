using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class AiWorkGate
{
    internal static bool AvailableTo(this AiWorkRule rule, bool root, bool barbarian) =>
        rule.Enabled && (root || rule.AllowsChildCorps) && (!barbarian || rule.AllowsBarbarians);

    internal static bool Calendar(GameClock clock, GameClock started, long key, AiWorkRule rule, bool advanced) =>
        clock.DayNumber - started.DayNumber >= (advanced ? rule.OpeningWaitDays / 2 : rule.OpeningWaitDays) &&
        (rule.PeriodDays <= 10 || clock.CycleDay(rule.PeriodDays, key) < 10);

    internal static int Attempts(AiWorkRule rule, bool advanced)
    {
        int coefficient = advanced ? 3 : 2;
        return (int)Math.Clamp((coefficient * (long)rule.MaximumAttempts + 1) / 3, 1, rule.MaximumAttempts);
    }
}
