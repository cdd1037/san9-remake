using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Planning;
using San9.Core.Domain;

namespace San9.Application.AI.Military;

// One ledger per work item. Confirmed arrivals claim space but do not supply a second convoy.
internal sealed class SupplyPost(Post home)
{
    public SettlementState Place => home.Place;
    public int Staff = home.Staff;
    public bool Front;
    public SupportPriority Priority;
    public long Pressure => home.Threat;
    public long Inbound = home.Incoming;
    public long FieldCredit => home.FieldCredit;
    public long Required;
    public long LocalRecruits;
    public long Staging;
    public long Surplus;
    public long Unreserved => Math.Min(Surplus, Math.Max(0, Place.Soldiers - home.Guard));
    public int? CommanderId => home.CommanderId;
    public bool CanReleaseTo(SupplyPost target) => home.Covers(target.Place.Id, target.Urgent);
    public long Room => Math.Max(0, home.Room - (Inbound - home.Incoming));
    public long Shortage => Math.Max(0, Required - Place.Soldiers - Inbound - LocalRecruits);
    public bool Urgent => Pressure > Place.Soldiers + Inbound;
    public long Demand => Math.Min(Room, Shortage > 0 ? Shortage : Inbound == 0 ? Staging : 0);
}
