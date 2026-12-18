namespace San9.Core.Simulation;

/// <summary>Countdown consumption relative to a displayed date and its command stage.</summary>
public static class PersonnelJourneyTiming
{
    public static long? InitialDays(PersistentTask task)
    {
        if (task.Journey is not { } journey) return null;
        if (journey.ReturnLeg is { } leg) return leg.CountdownDays;
        long days = task.Due.DayNumber - task.Started.DayNumber;
        if (task.Kind is TacticStudy.Kind or PersonnelMissions.SearchKind || DiplomacyJourney.IsDiplomatic(task)) return days;
        // Daily commands consume the first travel day on dispatch, including same-day arrivals.
        if (days == 0 && journey.Route.Origin == journey.Route.Destination) return 0;
        return days + 1;
    }

    public static long? RemainingDays(PersistentTask task, GameClock date, bool currentDateCommandsConsumed) =>
        InitialDays(task) is long days ? Math.Max(0, days - ElapsedDays(task, date, currentDateCommandsConsumed)) : null;

    public static int ElapsedDays(PersistentTask task, GameClock date, bool currentDateCommandsConsumed)
    {
        bool startedAfterCommands = task.Journey?.ReturnLeg?.AfterDailyCommands == true;
        int elapsed = Math.Max(0, task.ProgressDays - (startedAfterCommands ? 1 : 0));
        if (currentDateCommandsConsumed && !(startedAfterCommands && task.Started == date)) elapsed++;
        return elapsed;
    }
}
