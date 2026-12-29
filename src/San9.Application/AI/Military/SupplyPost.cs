using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military;

// One ledger per work item. Confirmed arrivals claim space but do not supply a second convoy.
internal sealed class SupplyPost(Post home, long available)
{
    public long ReliefShortage { get; private set; }
    private long reliefSent;
    private long AboveReserve => Math.Max(0, Available - home.LocalGuard);

    public SettlementState Place => home.Place;
    public long Available => available;
    public int Present => home.Present;
    public int Staff = home.Staff;
    public bool Front;
    public SupportPriority Priority;
    public long Pressure => home.Threat;
    public long Inbound { get; private set; } = home.Incoming;
    public long Required;
    public long LocalReplenishment;
    public bool CanStage;
    public bool CanSendFar => !Front || CanStage && home.LocalGuard == home.Reserve;
    public long ReadyMobile => Place.Soldiers + (long)home.Recovery - home.Reserve;
    public long MobileTarget;
    public long Staging;
    public long Surplus;
    private long RoutineSurplus => Front ? Math.Max(0, Surplus - ConvoySize) : Surplus;
    public int Deadline { get; private set; } = int.MaxValue;
    public int ReliefBy { get; private set; } = int.MaxValue;
    public bool SentRelief => reliefSent > 0;
    public long Unreserved => Math.Min(RoutineSurplus, Math.Max(0, Available - home.Hold()));
    public int? CommanderId => home.CommanderId;
    public long Idle => Place.Kind == SettlementKind.City && Present >= 2 && CanSendFar &&
        !SentRelief && Inbound == 0 ? Math.Min(Unreserved, Available - home.Hold() - MobileTarget) : 0;
    public bool CanReleaseTo(SupplyPost target) => home.Covers(target.Place.Id, target.Urgent);
    public long Room => Math.Max(0, home.Room - (Inbound - home.Incoming));
    // A timely column covers both goals. A late one only covers the standing supply goal.
    public long StockShortage => Math.Max(0, Required - Place.Soldiers - Inbound - LocalReplenishment);
    public long Shortage => Math.Max(ReliefShortage, StockShortage);
    public bool Urgent => ReliefShortage > 0;
    public long Demand => Math.Min(Room, Shortage > 0 ? Shortage : Inbound == 0 ? Staging : 0);

    public void SetRelief(SiegeForecast risk, ReliefNeed? need)
    {
        ReliefShortage = need?.Shortage ?? 0;
        ReliefBy = need?.Deadline ?? int.MaxValue;
        if (risk.FallDays <= ReinforcementWindow) Deadline = risk.ReliefDeadline;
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
        if (Front && target.Shortage == 0)
        {
            if (!CanStage || Inbound > 0) return 0;
            return Math.Min(Unreserved, Math.Max(0, Available - home.Reserve - MobileTarget - ConvoySize));
        }
        // Only a live deficit can borrow the extra front-line column. A real
        // counterattack or another protected assignment still ties it down.
        long limit = Front && target.Urgent && home.LocalGuard == home.Reserve
            ? Math.Max(RoutineSurplus, Math.Min(Surplus, target.ReliefShortage)) : RoutineSurplus;
        return Math.Min(limit, CanReleaseTo(target) ? AboveReserve : Math.Max(0, Available - home.Hold()));
    }

    public void Receive(uint soldiers, int days)
    {
        Inbound += soldiers;
        if (days <= ReliefBy) ReliefShortage = Math.Max(0, ReliefShortage - soldiers);
    }
}
