using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal sealed partial class PresentationIdentity
{
    private void Promote(TraineePromotion promotion)
    {
        var (person, graduate) = promotion;
        People[person.Id] = person;
        simulation = simulation with { Graduates = simulation.Graduates.SetItem(person.Id, graduate),
            Trainees = simulation.Trainees.Remove(graduate.ForceId) };
    }

    private void Absorb(UnitAbsorbedEvent absorbed)
    {
        foreach (var person in People.Values.Where(p => p.UnitId == absorbed.UnitId && p.Status != OfficerStatus.Dead).ToArray())
            Station(person, absorbed.SettlementId);
        Units.Remove(absorbed.UnitId);
    }

    private void AppointAdviser(AdviserAppointedEvent adviser)
    {
        Forces[adviser.ForceId] = Forces[adviser.ForceId] with { AdviserId = adviser.OfficerId };
        if (adviser.PreviousOfficerId is int prior) People[prior] = People[prior] with { Status = OfficerStatus.Serving };
        People[adviser.OfficerId] = People[adviser.OfficerId] with { Status = OfficerStatus.Strategist };
    }

    private void MarkDead(int id)
    {
        // Keep the last location for the subsequent succession/elimination report.
        var person = People[id];
        People[id] = person with { Status = OfficerStatus.Dead, IsCommander = false };
        ClearAdviser(person);
    }

    private void ClearAdviser(OfficerState person)
    {
        if (person.OwnerId is int owner && Forces[owner].AdviserId == person.Id)
            Forces[owner] = Forces[owner] with { AdviserId = null };
    }

    private void Station(OfficerState person, int place) =>
        People[person.Id] = person with { SettlementId = place, RegionId = null, UnitId = null };

    private void Post(int id, OfficerPosting result)
    {
        var person = People[id];
        if (person.OwnerId != result.ForceId || result.Status != OfficerStatus.Strategist) ClearAdviser(person);
        People[id] = person with
        {
            OwnerId = result.ForceId, Status = result.Status, OfficeId = result.OfficeId, IsCommander = result.IsCommander,
            IsDormant = result.IsDormant, SettlementId = result.SettlementId, UnitId = result.UnitId, RegionId = result.RegionId
        };
    }
}
