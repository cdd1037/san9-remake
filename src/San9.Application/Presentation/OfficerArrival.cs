using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal static class OfficerArrival
{
    public static CatalogCell Read(StrategySnapshot view, OfficerState person, PersistentTask? task, int? viewerForceId)
    {
        // Corps retain their root force as OwnerId. Visibility precedes applicability.
        if (person.OwnerId != viewerForceId) return new("**", IsUnavailable: true);
        if (person.UnitId is not null || task is null || PersonnelJourneyTiming.RemainingDays(task, view.World.Clock,
                view.World.Simulation.CurrentDateCountdownConsumed) is not long remaining)
            return CatalogCell.Unavailable;
        return remaining;
    }
}
