using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>One fact with its pre-event identities and the batch result for explicit outcome lookups.</summary>
internal readonly record struct PresentationOccurrence(StrategySnapshot Before, StrategySnapshot BatchAfter,
    WorldMessageContext Context, IReadOnlyList<DomainEvent> Events, int Index)
{
    internal DomainEvent Fact => Events[Index];

    // Declarations and result lines may need this change, without advancing the shared timeline.
    internal WorldMessageContext ResultContext()
    {
        var result = new PresentationIdentity(Before);
        result.Apply(Fact, Index);
        return Context.ForWorld(result.View.World);
    }
}

/// <summary>Advances committed identities in order and only materializes snapshots at publication boundaries.</summary>
internal sealed class PresentationTimeline(StrategySnapshot before, StrategySnapshot after,
    WorldMessageContext context, IReadOnlyList<DomainEvent> events)
{
    private readonly PresentationIdentity identities = new(before);
    private WorldMessageContext messages = context;
    private int next;

    internal StrategySnapshot ViewAt(int index)
    {
        if (index < next) throw new InvalidOperationException("Presentation cannot rewind within a batch.");
        while (next < index)
        {
            identities.Apply(events[next], next);
            next++;
        }
        return identities.View;
    }

    internal PresentationOccurrence At(int index)
    {
        var view = ViewAt(index);
        messages = messages.ForWorld(view.World);
        return new(view, after, messages.AtFact(events[index], index), events, index);
    }

    internal IEnumerable<PresentationOccurrence> Read(int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            // These facts have no message of their own. At() still applies every skipped fact,
            // including the prefix on resume, before materializing the next visible occurrence.
            if (events[index] is PersonAffiliationChangedEvent or FreeOfficerMigratedEvent or OfficerWithdrawnEvent
                or OfficerLoyaltyChangedEvent or CorpsAssignmentsChangedEvent) continue;
            yield return At(index);
        }
    }
}
