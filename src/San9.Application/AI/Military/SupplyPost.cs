using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

// One ledger per work item. Confirmed arrivals claim space but do not supply a second convoy.
internal sealed class SupplyPost(Post home)
{
    private long reliefShortage;
    private long reliefSent;
    private long AboveReserve => Math.Max(0, Place.Soldiers - home.Reserve);

    public SettlementState Place => home.Place;
    public int Present => home.Present;
    public int Staff = home.Staff;
    public bool Front;
    public SupportPriority Priority;
    public long Pressure => home.Threat;
    public long Inbound { get; private set; } = home.Incoming;
    public long FieldCredit => home.FieldCredit;
    public long Required;
    public long LocalRecruits;
    public long Staging;
    public long Surplus;
    public int Deadline { get; private set; } = int.MaxValue;
    public bool SentRelief => reliefSent > 0;
    public long Unreserved => Math.Min(Surplus, Math.Max(0, Place.Soldiers - home.Guard));
    public int? CommanderId => home.CommanderId;
    public bool CanReleaseTo(SupplyPost target) => home.Covers(target.Place.Id, target.Urgent);
    public long Room => Math.Max(0, home.Room - (Inbound - home.Incoming));
    // A timely column covers both goals. A late one only covers the standing supply goal.
    public long Shortage => Math.Max(reliefShortage, Required - Place.Soldiers - Inbound - LocalRecruits);
    public bool Urgent => reliefShortage > 0;
    public long Demand => Math.Min(Room, Shortage > 0 ? Shortage : Inbound == 0 ? Staging : 0);

    public void SetRelief(SiegeForecast risk, ReliefNeed? need)
    {
        reliefShortage = need?.Shortage ?? 0;
        if (risk.FallDays <= ReinforcementWindow || need is { Urgent: true })
            Deadline = risk.ReliefDeadline;
        else if (need is not null) Deadline = ResponseDays;
    }

    public void RecordReliefSent(uint soldiers)
    {
        reliefSent = Math.Min(ConvoySize, reliefSent + soldiers);
        Required = Math.Min(Place.Soldiers, home.Reserve) + reliefSent;
        Surplus = Math.Min(Surplus, AboveReserve);
        Deadline = ResponseDays;
    }

    public long AvailableFor(SupplyPost target)
    {
        if (target.SentRelief)
            return Front || SentRelief || Place.Kind != SettlementKind.City ? 0 : Math.Min(Unreserved, AboveReserve);
        return CanReleaseTo(target) ? Surplus : Unreserved;
    }

    public void Receive(uint soldiers)
    {
        Inbound += soldiers;
        reliefShortage = Math.Max(0, reliefShortage - soldiers);
    }
}
