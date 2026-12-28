using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.AI;

public sealed record DiplomaticVisit(
    [property: JsonRequired] AiWork Work,
    [property: JsonRequired] int SenderId,
    [property: JsonRequired] int RecipientId,
    [property: JsonRequired] GameClock Clock)
{
    internal bool Valid(WorldSnapshot world) =>
        Work is AiWork.Gift or AiWork.RequestAttack or AiWork.Surrender &&
        SenderId != RecipientId && world.Forces.Any(f => f.Id == SenderId) &&
        world.Forces.Any(f => f.Id == RecipientId) && Clock.IsXunBoundary &&
        Clock.DayNumber >= world.Simulation.Started.DayNumber && Clock.DayNumber <= world.Clock.DayNumber;

    internal bool Expired(GameClock now) => now.DayNumber - Clock.DayNumber >= (Work switch
    {
        AiWork.Gift => 120,
        AiWork.RequestAttack => 60,
        AiWork.Surrender => 90,
        _ => throw new InvalidOperationException("Unexpected diplomatic visit.")
    });
}

public sealed partial record AiState
{
    [JsonRequired] public ImmutableArray<DiplomaticVisit> RecentDiplomacy { get; init; } = [];

    internal bool CanVisit(AiWork work, int sender, int recipient, GameClock now) =>
        !RecentDiplomacy.Any(v => v.Work == work && v.RecipientId == recipient &&
            (v.SenderId == sender && !v.Expired(now) ||
             work == AiWork.RequestAttack && now.DayNumber - v.Clock.DayNumber < 30));

    // Resolve by task identity, even if dispatch and arrival share an operation
    // or a player's reply resumes a negotiation begun in a previous operation.
    internal AiState RecordDiplomacy(ImmutableArray<PersistentTask> prior, ImmutableArray<DomainEvent> events)
    {
        int Sender(Guid id) => prior.FirstOrDefault(t => t.Id == id)?.ForceId ??
            events.OfType<TaskStartedEvent>().First(e => e.Task.Id == id).Task.ForceId;
        var visits = RecentDiplomacy;
        foreach (var change in events)
        {
            DiplomaticVisit? visit = change switch
            {
                GiftResolvedEvent gift => new(AiWork.Gift, Sender(gift.TaskId), gift.TargetForceId, gift.Clock),
                AttackRequestResolvedEvent request when request.Outcome != AttackRequestOutcome.AlreadyAgreed =>
                    new(AiWork.RequestAttack, Sender(request.TaskId), request.RequestedForceId, request.Clock),
                SurrenderResolvedEvent surrender => new(AiWork.Surrender, surrender.RequesterForceId,
                    surrender.TargetForceId, surrender.Clock),
                _ => null
            };
            if (visit is null) continue;
            visits = visits.RemoveAll(v => v.Work == visit.Work && v.SenderId == visit.SenderId &&
                v.RecipientId == visit.RecipientId).Add(visit);
        }
        return visits == RecentDiplomacy ? this : this with { RecentDiplomacy = visits };
    }
}
