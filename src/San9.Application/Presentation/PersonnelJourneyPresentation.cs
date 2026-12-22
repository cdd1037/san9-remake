using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal static class PersonnelJourneyPresentation
{
    internal static ExecutionOutput Read(StrategySnapshot before, WorldMessageContext context, TextCatalog texts,
        PersonnelPresentationDefinition content, IReadOnlyList<DomainEvent> events, int index, Func<int, int> random, bool executionMap)
    {
        List<CommandMessage> messages = [];
        List<MapMessageRecord> records = [];
        Dictionary<string, MessageBinding> values = [];
        // A zero-day return may start and finish within the same publication.
        bool ReportTask(int force, int? corps, Guid? id = null, int? officer = null, long? sequence = null, int? home = null)
        {
            bool Matches(PersistentTask t) => t.ForceId == force && (id is Guid taskId
                ? t.Id == taskId : t.OfficerId == officer && t.Sequence == sequence);
            var task = before.World.Simulation.Tasks.FirstOrDefault(Matches) ??
                events.Take(index).OfType<TaskStartedEvent>().Select(e => e.Task).LastOrDefault(Matches);
            if (task is not null && task.ControllerId != "system") return before.IsPlayerTask(task);
            // Displaced officers and other system returns have no issuing player.
            return before.IsPlayerRoot(force, corps) || home is int destination &&
                before.IsPlayerRoot(force, before.World.Settlements.Single(s => s.Id == destination).CorpsId);
        }
        CommandMessage Produce(string role) => ProgressMessageProducer.Produce(content.Messages[role], context, texts, values, random);
        void Report(string promptRole, string recordRole, int force, int home,
            MapReportImportance importance = MapReportImportance.Summary, string? detail = null)
        {
            var result = Produce(executionMap ? recordRole : promptRole);
            if (detail is not null)
                result = result with { Message = result.Message with { BbCode = result.Message.BbCode + "\n" + detail } };
            if (executionMap)
                records.Add(new($"personnel-journey:{before.World.Revision}:{index}", result.Message, before.PlaceCell(home),
                    MapRecordColors.Resolve(before, before, force), importance));
            else messages.Add(result);
        }
        void BindArrival(int ruler, int home, IReadOnlyList<int> people, bool returning)
        {
            values["ruler"] = ProgressMessageProducer.Person(ruler);
            values["actor"] = ProgressMessageProducer.Person(people[0]);
            values["second"] = ProgressMessageProducer.Person(people.Count > 1 ? people[1] : people[0]);
            values["third"] = ProgressMessageProducer.Person(people.Count > 2 ? people[2] : people[0]);
            values["home"] = ProgressMessageProducer.Place(home);
            values["count"] = new(people.Count);
            values["remaining"] = new(Math.Max(0, people.Count - 2));
            values["return-kind"] = MessageBinding.Return(returning ? MessageReturnKind.Personnel : MessageReturnKind.Ordered);
        }
        if (events[index] is ReturnCargoDeliveredEvent delivered)
        {
            if (!ReportTask(delivered.ForceId, delivered.CorpsId, delivered.TaskId)) return new([], []);
            context = context.AtOccurrence(delivered.Clock);
            values["actor"] = ProgressMessageProducer.Person(delivered.OfficerId);
            values["amount"] = new(delivered.Received);
            string role = delivered.Resource == ResourceKind.Money ? "cargo-money" : "cargo-food";
            string? overflow = delivered.Received == delivered.Amount ? null : CommandText.Resolve(texts, "result.return-cargo-overflow",
                CommandText.Resolve(texts, delivered.Resource == ResourceKind.Money ? "label.money" : "label.food"), delivered.Amount - delivered.Received);
            Report(role, role + "-record", delivered.ForceId, delivered.DestinationId, MapReportImportance.Detailed, overflow);
        }
        else if (events[index] is ReturnCargoLostEvent lost)
        {
            if (!before.World.Simulation.Controls.Any(c => c.ForceId == lost.ForceId && c.Kind == ControllerKind.Player)) return new([], []);
            string text = CommandText.Resolve(texts, "result.return-cargo-lost", texts.Resolve(before.MessageSpeaker(lost.OfficerId).NameKey),
                CommandText.Resolve(texts, lost.Resource == ResourceKind.Money ? "label.money" : "label.food"), lost.Amount);
            records.Add(new($"return-cargo-lost:{before.World.Revision}:{index}", new("return-cargo-lost", lost.Clock, text), null,
                MapRecordColors.Resolve(before, before, lost.ForceId)));
        }
        else if (events[index] is PersonnelJourneyInterruptedEvent interrupted)
        {
            if (!ReportTask(interrupted.ForceId, interrupted.CorpsId, interrupted.TaskId)) return new([], []);
            context = context.AtOccurrence(interrupted.Clock);
            values["actor"] = ProgressMessageProducer.Person(interrupted.OfficerId);
            values["home"] = ProgressMessageProducer.Place(interrupted.DestinationId);
            values["command-name"] = new(0, OfficerCommands.JourneyOrder(interrupted.MissionKind, interrupted.Strategy));
            messages.Add(Produce("journey-interrupted"));
            Report("journey-withdrawal", "journey-interrupted-record", interrupted.ForceId, interrupted.DestinationId);
        }
        else if (events[index] is PersonnelReturnGroupEvent { RulerId: int leader } closing)
        {
            // Closing groups can mix manual and delegated orders at the same destination.
            var arrivals = events.Take(index).OfType<PersonnelReturnedEvent>().Where(e => e.Clock == closing.Clock &&
                e.DestinationId == closing.DestinationId && e.Arrival.ForceId == closing.ForceId && !e.Arrival.Notify)
                .ToLookup(e => e.OfficerId);
            var people = closing.OfficerIds.Where(id => ReportTask(closing.ForceId, closing.CorpsId,
                officer: id, sequence: arrivals[id].LastOrDefault()?.Arrival.Sequence)).ToArray();
            if (people.Length == 0) return new([], []);
            context = context.AtOccurrence(closing.Clock);
            BindArrival(leader, closing.DestinationId, people, returning: true);
            messages.Add(Produce("journey-arrived"));
        }
        else if (Arrival(events[index]) is { } arrival && arrival.Occurrence is { Notify: true, RulerId: int ruler } occurrence &&
            ReportTask(occurrence.ForceId, occurrence.SourceCorpsId, officer: arrival.OfficerId,
                sequence: occurrence.Sequence, home: arrival.Home))
        {
            // A multi-person move is represented by independent tasks. Announce the group after its last arrival fact.
            var group = events.Select((e, i) => (Value: Arrival(e), Index: i)).Where(e => e.Value is { } a &&
                a.Clock == arrival.Clock && a.Home == arrival.Home && a.Returning == arrival.Returning &&
                a.Occurrence.Notify && a.Occurrence.ForceId == occurrence.ForceId && a.Occurrence.Sequence == occurrence.Sequence).ToArray();
            if (group[^1].Index != index) return new([], []);
            var people = group.Select(e => e.Value!.OfficerId).Distinct().ToList();
            if (people.Remove(ruler)) people.Insert(0, ruler);
            context = context.AtOccurrence(arrival.Clock);
            BindArrival(ruler, arrival.Home, people, arrival.Returning);
            Report("journey-arrived", "journey-arrived-record", occurrence.ForceId, arrival.Home);
        }
        return new(messages, records);
    }

    private sealed record ArrivalFact(GameClock Clock, int OfficerId, int Home, bool Returning, PersonnelArrivalOccurrence Occurrence);
    private static ArrivalFact? Arrival(DomainEvent fact) => fact switch
    {
        OfficerMovedEvent e => new(e.Clock, e.OfficerId, e.DestinationId, false, e.Arrival),
        PersonnelReturnedEvent e => new(e.Clock, e.OfficerId, e.DestinationId, true, e.Arrival),
        _ => null
    };
}
