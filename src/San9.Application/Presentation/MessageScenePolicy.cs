using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public enum MessageSceneMode { Standard, Brief, Silent }

/// <summary>Reduce only already-visible feedback, before either playback path assigns cue identities.</summary>
public static class MessageScenePolicy
{
    private enum Treatment { Story, Result, Record }

    internal static void Apply(MessageSceneMode mode, StrategySnapshot view, IReadOnlyList<DomainEvent> events,
        int index, List<FeedbackBatch> batches)
    {
        var fact = events[index];
        bool reported = batches.Any(b => b.Output.Records.Count != 0);
        for (int i = 0; i < batches.Count; i++)
        {
            var batch = batches[i];
            var messages = batch.Output.Messages;
            if (messages.Count == 0) continue;
            var action = mode == MessageSceneMode.Silent ? Treatment.Record : Brief(view, events, fact, batch.Kind);
            var records = batch.Output.Records.ToList();
            List<CommandMessage> keep = [];
            bool hasResult = messages.Any(m => m.Line == SceneLine.Result);
            // The report names both rulers or summarizes the negotiation in one line.
            var summary = action != Treatment.Result || hasResult ? null : batch.Kind == FeedbackKind.WorldEvent
                ? batches.FirstOrDefault(b => b.Kind == FeedbackKind.Report)?.Output.Records.FirstOrDefault()
                : batch.Output.Records.FirstOrDefault();
            bool hasSummary = reported;
            for (int j = 0; j < messages.Count; j++)
            {
                var line = messages[j];
                if (line.RequiresAcknowledgement || line.MapSpeech is not null)
                {
                    keep.Add(mode == MessageSceneMode.Silent ? line with { WaitForMapSpeech = false } : line);
                    continue;
                }
                if (line.Line == SceneLine.Detail)
                {
                    records.Add(Record(batch.MessageId(j), line, MapReportImportance.Detailed));
                    continue;
                }
                bool last = j == messages.Count - 1;
                if (action == Treatment.Story || action == Treatment.Result &&
                    (line.Line == SceneLine.Result || !hasResult && summary is null && last))
                {
                    keep.Add(line);
                    continue;
                }
                // A report may already be emitted by a different producer for the same fact.
                // Keep the outcome, never a page-by-page transcript of the conversation.
                if (!hasSummary && batch.Kind is not (FeedbackKind.Casualty or FeedbackKind.Execution) &&
                    (hasResult ? line.Line == SceneLine.Result : last))
                {
                    records.Add(Record(batch.MessageId(j), line, MapReportImportance.Summary));
                    hasSummary = true;
                }
            }
            if (summary is not null) keep.Add(new(summary.Message, null, null));
            batches[i] = batch with { Output = new(keep, records) };
        }
    }

    private static Treatment Brief(StrategySnapshot view, IReadOnlyList<DomainEvent> events, DomainEvent fact, FeedbackKind kind)
    {
        bool Player(int? force) => view.World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == force);
        bool Involved(AllianceState alliance) => Player(alliance.TargetForceId) || Player(alliance.LeaderForceId) ||
            alliance.MemberForceIds.Any(id => Player(id));

        if (kind is FeedbackKind.Casualty or FeedbackKind.Execution) return Treatment.Record;
        if (kind == FeedbackKind.Mission)
            return fact is GiftResolvedEvent or AttackRequestResolvedEvent or PrisonerReturnResolvedEvent or SurrenderResolvedEvent
                ? Treatment.Result : Treatment.Record;
        if (kind == FeedbackKind.Strategy) return Treatment.Record;
        return fact switch
        {
            ForcesConsolidatedEvent or AllianceFormedEvent or AllianceVictoryEvent => Treatment.Result,
            AllianceEndedEvent ended when !Involved(ended.Alliance) => Treatment.Record,
            AllianceFormationFailedEvent => Treatment.Record,
            WarDeclaredEvent war => Player(war.AttackerForceId) || Player(war.DefenderForceId) ||
                war.BetrayedAlliance && view.World.Simulation.Alliance is { } alliance && Involved(alliance)
                ? Treatment.Result : Treatment.Record,
            PeerageChangedEvent rank when rank.Kind is PeerageChangeKind.Promotion or PeerageChangeKind.Investiture
                && !Player(rank.ForceId) => Treatment.Record,
            ForceLeaderChangedEvent => Treatment.Result,
            OfficerDiedEvent death when events.OfType<ForceLeaderChangedEvent>()
                .Any(s => s.PreviousId == death.OfficerId && s.Clock == death.Clock) => Treatment.Record,
            OfficerDiedEvent death when !Player(death.PreviousForceId) && death.PreviousStatus != OfficerStatus.Ruler &&
                !view.World.Forces.Any(f => f.LeaderId == death.OfficerId) => Treatment.Record,
            SettlementCapturedEvent capture when !view.Settlements.Any(s => s.Id == capture.SettlementId &&
                s.Kind == SettlementKind.City) => Treatment.Record,
            SearchResolvedEvent { Result: SearchResultKind.None or SearchResultKind.Money } => Treatment.Record,
            RecruitmentResolvedEvent recruit when kind == FeedbackKind.Personnel =>
                recruit.Success ? Treatment.Result : Treatment.Record,
            OfficerMovedEvent or PersonnelReturnedEvent or PersonnelReturnGroupEvent or PersonnelJourneyInterruptedEvent or
                ReturnCargoDeliveredEvent or TaskCompletedEvent or OfficerAbilityGrownEvent or TacticLearnedEvent or
                HighSpiritsExpiredEvent or UnitPolicyRespondedEvent or BattleConditionChangedEvent or
                ForceRelationChangedEvent or DiplomaticConflictsEndedEvent => Treatment.Record,
            AttackRequestEndedEvent => Treatment.Result,
            _ => Treatment.Story
        };
    }

    private static MapMessageRecord Record(string id, CommandMessage line, MapReportImportance importance) =>
        new($"{id}:record", line.Message, line.FocusLocation, Importance: importance);

    // These notifications have no corresponding event batch. Decisions themselves never enter this path.
    public static ExecutionOutputStep Notifications(MessageSceneMode mode, IReadOnlyList<CommandMessage> messages, string id)
    {
        if (mode == MessageSceneMode.Standard) return new(messages, []);
        List<CommandMessage> keep = [];
        List<MapMessageRecord> records = [];
        for (int i = 0; i < messages.Count; i++)
        {
            var line = messages[i];
            if (line.RequiresAcknowledgement || line.MapSpeech is not null ||
                mode == MessageSceneMode.Brief && line.Line != SceneLine.Detail)
                keep.Add(line);
            else records.Add(Record($"{id}:{i}", line, MapReportImportance.Detailed));
        }
        return new(keep, records);
    }
}
