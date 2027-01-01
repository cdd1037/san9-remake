using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>Occurrence identities projected from committed facts, without replaying gameplay rules.</summary>
internal sealed partial class PresentationIdentity(StrategySnapshot before)
{
    private readonly IdentityTable<ForceState> Forces = new(before.World.Forces, f => f.Id, "Force");
    private readonly IdentityTable<SettlementState> Places = new(before.World.Settlements, s => s.Id, "Settlement");
    private readonly IdentityTable<OfficerState> People = new(before.World.Officers, p => p.Id, "Person");
    private readonly IdentityTable<UnitState> Units = new(before.World.Units, u => u.Id, "Unit");
    private readonly IdentityTable<CorpsState> Corps = new(before.World.Corps, c => c.Id, "Corps");
    private readonly StrategySnapshot source = before;
    private StrategySnapshot? projected = before;
    private SimulationState simulation = before.World.Simulation;

    internal StrategySnapshot View => projected ??= source.ForWorld(source.World with
    {
        Simulation = simulation, Forces = Forces.View, Settlements = Places.View,
        Officers = People.View, Units = Units.View, Corps = Corps.View
    });

    // Keep the previous immutable list until this table changes. A new commander, for example,
    // does not require sorting and copying every settlement and unit again.
    private sealed class IdentityTable<T>(IReadOnlyList<T> initial, Func<T, int> key, string kind) where T : class
    {
        private Dictionary<int, T>? items;
        private Dictionary<int, T> Items => items ??= view!.ToDictionary(key);
        private IReadOnlyList<T>? view = initial;
        public IReadOnlyList<T> View => view ??= Values.OrderBy(key).ToImmutableArray();
        public IEnumerable<T> Values => Items.Values;
        public T this[int id]
        {
            get => Items.GetValueOrDefault(id) ?? throw new InvalidDataException($"Missing {kind} {id}.");
            set { Items[id] = value; view = null; }
        }
        public bool ContainsKey(int id) => Items.ContainsKey(id);
        public T? Remove(int id)
        {
            if (!Items.Remove(id, out var removed)) return null;
            view = null;
            return removed;
        }
    }

    internal void Apply(DomainEvent fact, int index = 0)
    {
        try { Project(fact); }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"Cannot project {fact.GetType().Name} at index {index}. {error.Message}", error);
        }
    }

    private void Project(DomainEvent fact)
    {
        switch (fact)
        {
            case TraineeEvent { Notice: TrainingNotice.Promoted } promotion:
                Promote(promotion.Promotion ?? throw new InvalidDataException("Missing trainee promotion result.")); break;
            case ISettlementResult { Result: { } place }:
                Places[place.Id] = place;
                if (fact is UnitAbsorbedEvent absorbed) Absorb(absorbed);
                break;
            case UnitPlacementEvent placement:
                Units[placement.UnitId] = placement.Result;
                if (fact is UnitDeployedEvent deployed)
                    foreach (int id in deployed.OfficerIds)
                        People[id] = People[id] with { UnitId = deployed.UnitId, SettlementId = null, IsCommander = false };
                break;
            case UnitTerminatedEvent terminated:
                // A partial battle stream may omit the separate personnel outcomes.
                foreach (var member in People.Values.Where(p => p.UnitId == terminated.UnitId && p.IsVisible).ToArray())
                    People[member.Id] = member with { UnitId = null };
                Units.Remove(terminated.UnitId); break;
            case ForceEliminatedEvent eliminated:
                Retire(eliminated.ForceId); break;
            case ForceLeaderChangedEvent leader:
                ChangeRuler(leader); break;
            case PeerageChangedEvent rank:
                Forces[rank.ForceId] = Forces[rank.ForceId] with { RankId = rank.RankId, CountryTitleId = rank.CountryTitleId };
                if (rank.Kind == PeerageChangeKind.Abdication) simulation = simulation with { ImperialCourtEnded = true };
                break;
            case EmperorTransferResolvedEvent { Invalidated: false, Choice: EmperorTransferChoice.Depose }:
                simulation = simulation with { ImperialCourtEnded = true }; break;
            case EmperorDeathEvent emperor:
                MarkDead(emperor.OfficerId); break;
            case OfficerDiedEvent death:
                MarkDead(death.OfficerId); break;
            case ForceCreatedEvent created:
                Found(created); break;
            case ForceActivatedBySearchEvent activation:
                Activate(activation); break;
            case CorpsAssignmentsChangedEvent assignments:
                foreach (var (id, corpsId) in assignments.Places) Places[id] = Places[id] with { CorpsId = corpsId };
                foreach (var (id, corpsId) in assignments.Units) Units[id] = Units[id] with { CorpsId = corpsId };
                break;
            case CorpsAppointmentEvent appointment:
                Governor(appointment); break;
            case CorpsDissolvedEvent dissolved:
                Dissolve(dissolved); break;
            case SettlementTransferredEvent transfer:
                TransferPlace(transfer.SettlementId, transfer.OwnerId); break;
            case PersonnelTerritoryTransferredEvent transfer:
                TransferPlace(transfer.PlaceId, transfer.ForceId); break;
            case OfficerLoyaltyChangedEvent loyalty:
                People[loyalty.OfficerId] = People[loyalty.OfficerId].WithLoyalty(loyalty.ForceId, loyalty.Current);
                break;
            case OfficerPostingEvent posting:
                // Founding publishes the members before the new force exists.
                if (posting is PersonAffiliationChangedEvent { ForceId: int recipient } && !Forces.ContainsKey(recipient)) return;
                Post(posting.OfficerId, posting.Result); break;
            case TaskStartedEvent { NewServicePlaceId: int destination } started:
                Station(People[started.Task.OfficerId] with { IsCommander = false }, destination); break;
            case PersonnelArrivalEvent arrival:
                Station(People[arrival.OfficerId], arrival.DestinationId); break;
            case CommanderChangedEvent commander:
                if (commander.PreviousId is int old) People[old] = People[old] with { IsCommander = false };
                if (commander.OfficerId is int next) People[next] = People[next] with { IsCommander = true };
                break;
            case UnitCommanderChangedEvent commander:
                var unit = Units[commander.Unit.Id];
                Units[unit.Id] = unit with { CommanderId = commander.OfficerId }; break;
            case OfficeAssignedEvent office:
                People[office.OfficerId] = People[office.OfficerId] with { OfficeId = office.OfficeId }; break;
            case AdviserAppointedEvent adviser:
                AppointAdviser(adviser); break;
            default:
                return;
        }
        projected = null;
    }
}
