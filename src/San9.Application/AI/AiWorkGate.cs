using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class AiWorkGate
{
    // Existing packages and saves embed the original monthly default. Keep custom schedules intact.
    private static readonly AiWorkRule MonthlyReturn = new(150, 30, 1, false, false);

    internal static AiWorkRule EffectiveRule(AiWork work, AiWorkRule rule) =>
        work == AiWork.ReturnPrisoner && rule == MonthlyReturn ? AiDefinition.Default.WorkRules[work] : rule;

    internal static bool Calendar(GameClock clock, GameClock started, long key, AiWorkRule rule, bool advanced) =>
        clock.DayNumber - started.DayNumber >= (advanced ? rule.OpeningWaitDays / 2 : rule.OpeningWaitDays) &&
        (rule.PeriodDays <= 10 || clock.CycleDay(rule.PeriodDays, key) < 10);

    internal static int Attempts(AiWorkRule rule, bool advanced, AiGroup group)
    {
        int coefficient = (advanced ? 3 : 2) - (group == AiGroup.ReducedActivity ? 1 : 0);
        return (int)Math.Clamp((coefficient * (long)rule.MaximumAttempts + 1) / 3, 1, rule.MaximumAttempts);
    }
}
