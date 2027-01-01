using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal sealed partial class PresentationIdentity
{
    private int? Root(int owner) => Corps.Values.SingleOrDefault(c => c.OwnerId == owner && c.IsRoot)?.Id;

    private void ChangeRuler(ForceLeaderChangedEvent leader)
    {
        var force = Forces[leader.ForceId];
        Forces[force.Id] = force with { LeaderId = leader.OfficerId,
            AdviserId = force.AdviserId == leader.OfficerId ? null : force.AdviserId };
        if (Root(force.Id) is int root) Corps[root] = Corps[root] with { LeaderId = leader.OfficerId };
        if (leader.PreviousId is int previous && People[previous].Status == OfficerStatus.Ruler)
            People[previous] = People[previous] with { Status = OfficerStatus.Serving };
        People[leader.OfficerId] = People[leader.OfficerId] with { Status = OfficerStatus.Ruler, OfficeId = null };
    }

    private void Activate(ForceActivatedBySearchEvent activation)
    {
        int owner = activation.ActivatedForceId;
        Forces[owner] = Forces[owner] with { IsDormant = false };
        foreach (int place in activation.SettlementIds)
            Places[place] = Places[place] with { IsDormant = false, OwnerId = owner, CorpsId = Places[activation.CityId].CorpsId };
        foreach (int person in activation.OfficerIds)
            People[person] = People[person] with { IsDormant = false };
    }

    private void Found(ForceCreatedEvent created)
    {
        int owner = created.ForceId, founder = created.FounderId, city = created.SettlementId;
        Forces[owner] = created.Result.Force;
        Corps[created.Result.Root.Id] = created.Result.Root;
        Places[city] = Places[city] with { OwnerId = owner, CorpsId = created.Result.Root.Id };
        foreach (int id in created.MemberIds)
        {
            ClearAdviser(People[id]);
            Station(People[id] with { OwnerId = owner, Status = id == founder ? OfficerStatus.Ruler : OfficerStatus.Serving,
                IsCommander = id == founder, OfficeId = null }, city);
        }
    }

    private void TransferPlace(int id, int owner)
    {
        var place = Places[id];
        Places[id] = place with { OwnerId = owner, CorpsId = Root(owner) };
        foreach (var unit in Units.Values.Where(u => u.IsEmbedded && u.ServicePlaceId == id && u.OwnerId == place.OwnerId).ToArray())
            Units[unit.Id] = unit with { OwnerId = owner, CorpsId = Root(owner) };
    }

    private void Retire(int id)
    {
        Forces[id] = Forces[id] with { IsEliminated = true, LeaderId = null, AdviserId = null, CountryTitleId = null };
        simulation = simulation with { Trainees = simulation.Trainees.Remove(id) };
    }

    private void Governor(CorpsAppointmentEvent appointment)
    {
        int id = appointment.CorpsId, leader = appointment.LeaderId;
        if (Corps.ContainsKey(id) && Corps[id].LeaderId != leader) ReleaseGovernor(Corps[id].LeaderId);
        Corps[id] = appointment.Result;
        People[leader] = People[leader] with { Status = OfficerStatus.Governor };
        ClearAdviser(People[leader]);
    }

    private void ReleaseGovernor(int? id)
    {
        if (id is int leader && People[leader].Status == OfficerStatus.Governor)
            People[leader] = People[leader] with { Status = OfficerStatus.Serving };
    }

    private void Dissolve(CorpsDissolvedEvent dissolved)
    {
        if (Corps.Remove(dissolved.CorpsId) is not { } removed) return;
        ReleaseGovernor(removed.LeaderId);
        int? destination = dissolved.DestinationCorpsId < 0 ? null : dissolved.DestinationCorpsId;
        foreach (var place in Places.Values.Where(s => s.CorpsId == removed.Id).ToArray())
            Places[place.Id] = place with { CorpsId = destination };
        foreach (var unit in Units.Values.Where(u => u.CorpsId == removed.Id).ToArray())
            Units[unit.Id] = unit with { CorpsId = destination };
    }
}
