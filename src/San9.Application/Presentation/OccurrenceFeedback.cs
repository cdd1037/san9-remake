using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal enum FeedbackKind { Outcome, Progress, Execution, Capture, Casualty, WorldEvent, Report, MapSpeech, Mission, Strategy, Personnel, Task }

internal sealed record FeedbackBatch(long Revision, int FactIndex, FeedbackKind Kind, ExecutionOutputStep Output)
{
    internal static string MessageId(long revision, int factIndex, FeedbackKind kind, int index) => $"feedback:{revision}:{factIndex}:{kind}:message:{index}";
    internal string MessageId(int index) => MessageId(Revision, FactIndex, Kind, index);
    internal string RecordId(int index) => $"feedback:{Revision}:{FactIndex}:{Kind}:record:{index}";
}

/// <summary>Owns feedback generation and identity; consumers choose only when each item is published.</summary>
internal static class OccurrenceFeedback
{
    internal static IReadOnlyList<FeedbackBatch> Read(PresentationOccurrence occurrence, TextCatalog texts,
        CommandPresentation content,
        IReadOnlySet<Guid>? alreadyPresented = null, bool executionMap = true, MessageSceneMode scenes = MessageSceneMode.Standard)
    {
        var (before, after, context, events, index) = occurrence;
        var fact = occurrence.Fact;
        List<FeedbackBatch> batches = [];
        List<CommandMessage> messages = [];
        List<MapMessageRecord> records = [];
        void Flush(FeedbackKind kind)
        {
            if (messages.Count + records.Count == 0) return;
            // Freeze dialogue speakers here so delayed playback never looks them up in the final world.
            for (int i = 0; i < messages.Count; i++) messages[i] = context.WithSpeaker(messages[i]);
            batches.Add(new(before.World.Revision, index, kind, new(messages.ToArray(), records.ToArray())));
            messages.Clear(); records.Clear();
        }
        if (fact is TraineeEvent training)
        {
            messages.AddRange(TrainingDialogue.Feedback(before, after, context, texts, content.Decisions, training));
            Flush(FeedbackKind.Personnel);
        }
        var nonExecutionPolicy = !executionMap && fact is UnitPolicyRespondedEvent policy &&
            ProgressFeedback.IsPolicyDecision(policy.Response) ? policy : null;
        if (content.Progress is { } feedback)
        {
            var outcome = OutcomeFeedback.Read(occurrence, texts, feedback, executionMap);
            messages.AddRange(outcome.Messages); records.AddRange(outcome.Records);
            Flush(FeedbackKind.Outcome);
            if (nonExecutionPolicy is null && (executionMap || fact is not OfficerAbilityGrownEvent))
                records.AddRange(ProgressFeedback.Records(before, after, context, texts, feedback, events, index));
            if (nonExecutionPolicy is not null)
                messages.AddRange(ProgressFeedback.PolicyPrompts(before, context, texts, feedback, nonExecutionPolicy, index));
            if (!executionMap && fact is OfficerAbilityGrownEvent)
                messages.AddRange(ProgressFeedback.GrowthPrompts(before, context, texts, feedback, [fact]));
        }
        Flush(FeedbackKind.Progress);
        var random = new StableRandom(StableRandom.DeriveSeed((ulong)before.World.Revision, $"publication:{index}"));
        int Pick(int count) => (int)(random.NextUInt64() % (ulong)count);
        if (fact is OfficerDiedEvent { Cause: OfficerDeathCause.Execution } death && content.Execution is { } execution &&
            events.OfType<PrisonerExecutedEvent>().SingleOrDefault(e => e.OfficerId == death.OfficerId && e.Clock == death.Clock) is { } executed)
        {
            bool Player(int? force) => before.World.Simulation.Controls.Any(c => c.ForceId == force && c.Kind == ControllerKind.Player);
            if (Player(executed.ExecutingForceId) || Player(death.PreviousForceId))
            {
                var sequence = ExecutionPresentation.Create(context.AtOccurrence(death.Clock), execution, executed, Pick);
                messages.AddRange(Player(executed.ExecutingForceId) ? sequence : sequence.Skip(2));
            }
        }
        Flush(FeedbackKind.Execution);
        if (content.Capture is { } captureContent && fact is SettlementCapturedEvent captured)
            messages.AddRange(CapturePresentation.Create(before, context, texts, captureContent, captured));
        Flush(FeedbackKind.Capture);
        if (content.Events is { } eventContent)
        {
            if (fact is OfficerDiedEvent casualty && casualty.Cause is OfficerDeathCause.Melee or OfficerDeathCause.Sniping or OfficerDeathCause.Duel)
            {
                string role = casualty.Cause switch { OfficerDeathCause.Melee => "melee-announcement", OfficerDeathCause.Sniping => "sniping-announcement", _ => "duel-announcement" };
                messages.Add(ProgressMessageProducer.Produce(eventContent.Messages[role], context.AtOccurrence(casualty.Clock), texts,
                    new Dictionary<string, MessageBinding> { ["actor"] = ProgressMessageProducer.Person(casualty.OfficerId) }, Pick));
            }
            Flush(FeedbackKind.Casualty);
            var scene = WorldEventPresentation.ReadOccurrence(occurrence, texts, eventContent);
            messages.AddRange(scene.Messages); records.AddRange(scene.Records);
        }
        Flush(FeedbackKind.WorldEvent);
        if (content.Progress is { } progress)
        {
            records.AddRange(ProgressMessages.ReadOccurrence(occurrence, texts, progress));
            Flush(FeedbackKind.Report);
            if (nonExecutionPolicy is null)
                messages.AddRange(MapNotificationSpeeches.Read(before, after, context, texts, progress, fact, index));
        }
        Flush(FeedbackKind.MapSpeech);
        bool interruptedJourney = content.Personnel is not null && fact is TaskCancelledEvent cancelled &&
            events.OfType<PersonnelJourneyInterruptedEvent>().Any(e => e.TaskId == cancelled.TaskId);
        var mission = MissionPresentation.Results(before, texts, interruptedJourney ? [] : [fact], alreadyPresented, content.Missions, context, content.Decisions.People);
        messages.AddRange(mission.Messages);
        records.AddRange(mission.Records);
        Flush(FeedbackKind.Mission);
        var strategy = StrategyFeedback.Read(before, after, context, texts, content, fact, index);
        messages.AddRange(strategy.Messages); records.AddRange(strategy.Records);
        Flush(FeedbackKind.Strategy);
        if (content.Personnel is { } personnel && fact is SearchResolvedEvent or RecruitmentResolvedEvent)
        {
            var clock = fact is SearchResolvedEvent search ? search.Clock : ((RecruitmentResolvedEvent)fact).Clock;
            DomainEvent[] related = fact is RecruitmentResolvedEvent recruitment
                ? new[] { fact }.Concat(events.Skip(index + 1).TakeWhile(e => e is not RecruitmentResolvedEvent)
                    .OfType<PersonnelTerritoryTransferredEvent>().Where(e => e.OfficerId == recruitment.TargetOfficerId &&
                        e.Clock == recruitment.Clock && e.ForceId == recruitment.Occurrence.ForceId)).ToArray()
                : [fact];
            messages.AddRange(PersonnelPresentation.Results(before, context.AtOccurrence(clock), texts, personnel, related, Pick));
        }
        Flush(FeedbackKind.Personnel);
        if (content.Personnel is { } journeys && fact is PersonnelJourneyInterruptedEvent or PersonnelArrivalEvent or PersonnelReturnGroupEvent or
            ReturnCargoDeliveredEvent or ReturnCargoLostEvent)
        {
            var journey = PersonnelJourneyPresentation.Read(before, context, texts, journeys, events, index, Pick, executionMap);
            messages.AddRange(journey.Messages); records.AddRange(journey.Records);
        }
        Flush(FeedbackKind.Personnel);
        if (fact is TaskCompletedEvent completed)
            messages.AddRange(ExecutionMessages.Read(before, context.AtOccurrence(completed.Clock), texts, content.Decisions,
                new[] { fact }.Concat(events.OfType<TacticLearnedEvent>()).ToArray()));
        Flush(FeedbackKind.Task);
        if (scenes != MessageSceneMode.Standard && batches.Count != 0)
            MessageScenePolicy.Apply(scenes, before, events, index, batches);
        return batches;
    }
}
