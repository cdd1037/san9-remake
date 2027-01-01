using System.Collections.Immutable;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>Produces retained scenes from committed facts without consuming gameplay randomness.</summary>
public static class WorldEventPresentation
{
    public static ExecutionOutput Read(StrategySnapshot before, StrategySnapshot after,
        WorldMessageContext context, TextCatalog texts, EventPresentationDefinition content,
        IReadOnlyList<DomainEvent> events, int index)
    {
        var timeline = new PresentationTimeline(before, after, context, events);
        return ReadOccurrence(timeline.At(index), texts, content);
    }

    internal static ExecutionOutput ReadOccurrence(PresentationOccurrence occurrence, TextCatalog texts,
        EventPresentationDefinition content) => new WorldEventSceneBuilder(occurrence, texts, content).Build();
}
