using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal static class ProgressMessageProducer
{
    internal static MessageBinding Person(int id) => MessageBinding.Reference(MessageEntityKind.Person, id);
    internal static MessageBinding Force(int id) => MessageBinding.Reference(MessageEntityKind.Force, id);
    internal static MessageBinding Place(int id) => MessageBinding.Reference(MessageEntityKind.Settlement, id);
    internal static CommandMessage Produce(DecisionMessageDefinition definition, WorldMessageContext context,
        TextCatalog texts, IReadOnlyDictionary<string, MessageBinding> values, Func<int, int> random)
    {
        var inputs = MessageGraph.Requirements(definition.Key, texts.Messages).Bindings
            .ToDictionary(slot => slot, slot => values[definition.Bindings[slot]]);
        return new(context.Produce(definition.Key, inputs, random),
            definition.Speaker is { } role ? values[role].Entity!.Id : null, definition.Sound);
    }
}

/// <summary>Public outcomes in commit order. Low-level resource and movement events are not reports.</summary>
public static class ProgressMessages
{
    public static IReadOnlyList<MapMessageRecord> Read(StrategySnapshot before, StrategySnapshot after,
        WorldMessageContext context, TextCatalog texts, ProgressPresentationDefinition content,
        IReadOnlyList<DomainEvent> events, int? eventIndex = null)
    {
        var timeline = new PresentationTimeline(before, after, context, events);
        List<MapMessageRecord> result = [];
        int end = eventIndex is int selected ? selected + 1 : events.Count;
        foreach (var occurrence in timeline.Read(eventIndex ?? 0, end))
            result.AddRange(ReadOccurrence(occurrence, texts, content));
        return result;
    }

    internal static IReadOnlyList<MapMessageRecord> ReadOccurrence(PresentationOccurrence entry,
        TextCatalog texts, ProgressPresentationDefinition content)
    {
        var (before, after, context, events, index) = entry;
        List<MapMessageRecord> result = [];
        bool Player(int? force) => force is int id && before.World.Simulation.Controls.Any(c => c.ForceId == id && c.Kind == ControllerKind.Player);
        bool DirectPlayer(BattleObjectContext? obj) =>
            obj is { ForceId: int force } && before.IsPlayerRoot(force, obj.CorpsId);
        MapCell? PlaceLocation(int id) => before.Settlements.Concat(after.Settlements).FirstOrDefault(s => s.Id == id) is { } place
            ? new(place.X, place.Y) : null;
        MapCell? UnitLocation(int id) => OccurrenceLocation.UnitLocation(entry, id);
        MapCell? PersonLocation(int id) => before.World.Officers.SingleOrDefault(p => p.Id == id) is { } person
            ? person.SettlementId is int place ? PlaceLocation(place) : person.UnitId is int unit
                ? UnitLocation(unit) : null : null;
        var fact = entry.Fact;
        string? role = null;
        var importance = MapReportImportance.Summary;
        GameClock clock = after.World.Clock;
        MapCell? location = null;
        int? colorForce = null;
        List<BattleObjectContext> objects = [];
        Dictionary<string, MessageBinding> values = [];
        void Person(string name, int id) => values[name] = ProgressMessageProducer.Person(id);
        void Force(string name, int id) => values[name] = ProgressMessageProducer.Force(id);
        void Place(int id) { values["place"] = ProgressMessageProducer.Place(id); location = PlaceLocation(id); }
        switch (fact)
        {
            case BattleContactStartedEvent contact when Player(contact.Participant.ForceId):
                var participant = contact.Participant;
                if (!participant.IsSettlement && participant.CommanderId is null) break;
                clock = contact.Clock; objects.Add(participant); objects.Add(contact.Opponent);
                colorForce = participant.ForceId;
                location = participant.Position is { } contactPosition ? MapCoordinates.Cell(contactPosition) : PlaceLocation(participant.Id);
                if (participant.IsSettlement) { Place(participant.Id); role = "settlement-contact"; }
                else { Person("actor", participant.CommanderId!.Value); role = "unit-contact"; }
                break;
            case UnitWaypointReachedEvent waypoint:
                clock = waypoint.Clock; colorForce = waypoint.Unit.ForceId;
                location = MapCoordinates.Cell(waypoint.Position);
                objects.Add(waypoint.Unit with { Position = waypoint.Position });
                values["unit"] = MessageBinding.Reference(MessageEntityKind.Unit, waypoint.Unit.Id);
                role = "waypoint-reached";
                break;
            case UnitDefeatedEvent lost when lost.Reason is UnitTerminationReason.Defeated or UnitTerminationReason.MoraleCollapsed && lost.Target is { } target:
                clock = lost.Clock; objects.Add(target); location = target.Position is { } point ? MapCoordinates.Cell(point) : target.ServicePlaceId is int home ? PlaceLocation(home) : null;
                colorForce = target.ForceId;
                values["unit"] = MessageBinding.Reference(target.IsSettlement ? MessageEntityKind.Settlement : MessageEntityKind.Unit, target.Id);
                role = "unit-lost";
                if (lost.Reason == UnitTerminationReason.MoraleCollapsed && DirectPlayer(target))
                { role = "unit-morale-collapsed"; break; }
                if (!DirectPlayer(target) && !DirectPlayer(lost.Source))
                {
                    if (target.ForceId is not int owner) { role = null; break; }
                    Force("enemy-force", owner); role = "unit-lost-other"; colorForce = null; importance = MapReportImportance.Detailed;
                }
                else if (lost.Source is { } source && DirectPlayer(source) && target.CommanderId is int commander)
                {
                    objects.Add(source); values["unit"] = MessageBinding.Reference(source.IsSettlement ? MessageEntityKind.Settlement : MessageEntityKind.Unit, source.Id);
                    Person("other", commander); Force("enemy-force", target.ForceId!.Value); role = "unit-defeated"; colorForce = source.ForceId;
                }
                break;
            case BattleWoundedCapturedEvent wounded when wounded.Received > 0 &&
                (DirectPlayer(wounded.Captor) || DirectPlayer(wounded.Defeated)):
                clock = wounded.Clock; objects.Add(wounded.Defeated); objects.Add(wounded.Captor);
                location = wounded.Defeated.Position is { } defeatPosition ? MapCoordinates.Cell(defeatPosition) : PlaceLocation(wounded.Defeated.Id);
                values["unit"] = MessageBinding.Reference(wounded.Defeated.IsSettlement ? MessageEntityKind.Settlement : MessageEntityKind.Unit, wounded.Defeated.Id);
                colorForce = DirectPlayer(wounded.Captor) ? wounded.Captor.ForceId : wounded.Defeated.ForceId;
                Force("force", wounded.Captor.ForceId!.Value);
                role = DirectPlayer(wounded.Captor) ? "battle-wounded-captured" : "battle-wounded-lost";
                importance = MapReportImportance.Detailed;
                break;
            case BattleVictoryMoraleChangedEvent morale when DirectPlayer(morale.Victor):
                clock = morale.Clock; objects.Add(morale.Victor); colorForce = morale.Victor.ForceId;
                location = morale.Victor.Position is { } victoryPosition ? MapCoordinates.Cell(victoryPosition) : PlaceLocation(morale.Victor.Id);
                values["unit"] = MessageBinding.Reference(morale.Victor.IsSettlement ? MessageEntityKind.Settlement : MessageEntityKind.Unit, morale.Victor.Id);
                role = "battle-victory-morale"; importance = MapReportImportance.Detailed;
                break;
            case SettlementCapturedEvent captured when captured.Attacker is { ForceId: not null } attackingSource:
            {
                bool attackerIsPlayer = Player(attackingSource.ForceId);
                bool defenderIsPlayer = Player(captured.PreviousOwnerId);
                bool captureLost = defenderIsPlayer && !attackerIsPlayer;
                clock = captured.Clock; Place(captured.SettlementId); Force("force", attackingSource.ForceId!.Value);
                colorForce = attackerIsPlayer ? attackingSource.ForceId :
                    defenderIsPlayer ? captured.PreviousOwnerId : captured.Source.ForceId;
                role = "territory-changed";
                if (!attackerIsPlayer && !defenderIsPlayer && !Player(captured.Source.ForceId))
                {
                    if (captured.Source.ForceId is int recipient) Force("force", recipient);
                    importance = MapReportImportance.Detailed;
                    if (captured.Destroyed) role = "facility-destroyed-other";
                    else if (captured.PreviousOwnerId is int previousOwner)
                    { Force("enemy-force", previousOwner); role = "territory-changed-other"; }
                    else { role = null; break; }
                }
                else if (captured.Destroyed)
                {
                    role = "facility-destroyed";
                    if (attackerIsPlayer && attackingSource.CommanderId is int destroyer)
                    { Person("actor",destroyer); role = "facility-won"; }
                }
                else if (attackingSource.CommanderId is int capturingCommander)
                { Person("actor", capturingCommander); role = captureLost ? "settlement-lost" : "settlement-won"; }
                else if (captured.Source.ForceId is int recipient)
                {
                    Force("force", recipient);
                    role = captureLost ? "territory-lost" : "territory-changed";
                }
                break;
            }
            case FacilityDestroyedEvent destroyed:
                clock = destroyed.Clock; Place(destroyed.SettlementId);
                colorForce = Player(destroyed.Source.ForceId) ? destroyed.Source.ForceId : destroyed.PreviousOwnerId;
                role = "facility-destroyed";
                if (!Player(destroyed.Source.ForceId) && !Player(destroyed.PreviousOwnerId))
                { role = "facility-destroyed-other"; importance = MapReportImportance.Detailed; }
                else if (Player(destroyed.Source.ForceId) && destroyed.Source.CommanderId is int demolisher)
                { Person("actor",demolisher); role = "facility-won"; }
                break;
            case FacilityConstructionChangedEvent { Phase: "completed", Occurrence: { } construction } built when Player(construction.ForceId):
                role = "construction-completed"; clock = built.Clock; Place(built.SettlementId);
                colorForce = construction.ForceId;
                break;
            case UnitAbsorbedEvent delivered when delivered.WasTransport && Player(delivered.Source.ForceId) && delivered.Source.CommanderId is int deliveringCommander:
                role = "transport-completed"; clock = delivered.Clock; Place(delivered.SettlementId); Person("actor", deliveringCommander); colorForce = delivered.Source.ForceId;
                break;
            case OfficerCapturedEvent captured when Player(captured.CaptorId) || Player(before.World.Officers.Single(p => p.Id == captured.OfficerId).OwnerId):
                if (events.OfType<BattlePersonnelResolvedEvent>().Any(e => e.Clock == captured.Clock && e.CapturedIds.Contains(captured.OfficerId))) break;
                int? capturedOwner = before.World.Officers.Single(p => p.Id == captured.OfficerId).OwnerId;
                role = Player(captured.CaptorId) ? "enemy-captured" : "person-captured"; clock = captured.Clock; Person("actor", captured.OfficerId); Force("force", captured.CaptorId);
                colorForce = Player(capturedOwner) ? capturedOwner : captured.CaptorId;
                location = captured.Result.SettlementId is int prison ? PlaceLocation(prison) : captured.Result.UnitId is int unit
                    ? UnitLocation(unit) : PersonLocation(captured.OfficerId);
                break;
            case ForceLeaderChangedEvent succession when succession.PreviousId is int previous:
                role = "ruler-succeeded"; clock = succession.Clock; Person("actor", succession.OfficerId); Person("other", previous);
                colorForce = succession.ForceId; location = PersonLocation(previous);
                break;
            case ForceEliminatedEvent eliminated:
                role = "force-eliminated"; clock = eliminated.Clock; Force("force", eliminated.ForceId); colorForce = eliminated.ForceId;
                location = before.World.Forces.Single(f => f.Id == eliminated.ForceId).LeaderId is int ruler ? PersonLocation(ruler) : null;
                break;
            case OfficerDiedEvent death when death.Cause is
                OfficerDeathCause.Natural or OfficerDeathCause.Melee or OfficerDeathCause.Sniping or OfficerDeathCause.Duel:
                var deceased = OccurrenceLocation.Death(before.World, death);
                if (!Player(death.PreviousForceId) &&
                    (death.Cause != OfficerDeathCause.Natural || !deceased.Ruler && !Player(deceased.Captor))) break;
                role = death.Cause switch { OfficerDeathCause.Natural => "natural-death", OfficerDeathCause.Melee => "melee-death", OfficerDeathCause.Sniping => "sniping-death", _ => "duel-death" };
                clock = death.Clock; Person("actor", death.OfficerId); colorForce = death.PreviousForceId;
                if (death.Cause == OfficerDeathCause.Natural)
                {
                    if (deceased.Ruler) role = "ruler-death";
                    else if (deceased.Captor is int captor)
                    {
                        role = "captive-death";
                        Force("force",captor);
                    }
                    else
                    {
                        values["corps"] = deceased.Corps is int direct ? MessageBinding.Reference(MessageEntityKind.Corps,direct)
                            : ProgressMessageProducer.Force(death.PreviousForceId!.Value);
                        Force("force",death.PreviousForceId!.Value);
                    }
                }
                location = death.PreviousSettlementId is int place ? PlaceLocation(place) : death.PreviousUnitId is int deathUnit
                    ? UnitLocation(deathUnit) : PersonLocation(death.OfficerId);
                break;
        }
        if (role is null) return [];
        if (fact is FacilityConstructionChangedEvent { Result: not null })
            context = entry.ResultContext();
        var occurrence = context.AtOccurrence(clock, objects.ToArray());
        string identity = $"report:{before.World.Revision}:{index}:{role}";
        var random = new StableRandom(StableRandom.DeriveSeed((ulong)before.World.Revision,$"report-text:{index}:{role}"));
        var message = ProgressMessageProducer.Produce(content.Records[role], occurrence, texts, values,n => (int)(random.NextUInt64() % (ulong)n));
        result.Add(new(identity, message.Message, location,
            MapRecordColors.Resolve(before, after, colorForce), importance));
        if (role is "settlement-won" or "settlement-lost")
        {
            string territoryRole = role == "settlement-won" ? "territory-changed" : "territory-lost";
            if (fact is SettlementCapturedEvent { Source.ForceId: int recipient }) Force("force", recipient);
            var territory = ProgressMessageProducer.Produce(content.Records[territoryRole],occurrence,texts,values,
                n => (int)(random.NextUInt64() % (ulong)n));
            result.Add(new($"report:{before.World.Revision}:{index}:{territoryRole}",
                territory.Message, location, territoryRole == "territory-changed" && fact is SettlementCapturedEvent capture
                    ? MapRecordColors.Resolve(before, after, capture.Source.ForceId) : result[^1].ForceColorCode));
        }
        return result;
    }
}
