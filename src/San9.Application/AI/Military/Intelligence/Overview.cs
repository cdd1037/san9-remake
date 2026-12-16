using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class Post(SettlementState place)
{
    internal SettlementState Place => place;
    internal long Threat;
    internal ReliefNeed? Relief;
    internal bool ReliefChecked;
    internal long Reserve;
    internal long Protected;
    internal long Guard => Protected == 0 ? 0 : Reserve + Protected;
    internal int? ThreatId;
    internal int? Defends;
    internal bool ProtectsUrgent;
    internal bool Covers(int? target, bool urgent) => target is not null &&
        (Defends == target || urgent && !ProtectsUrgent);
    internal int? CommanderId;
    internal long Incoming;
    internal long IncomingWounded;
    internal long FieldCredit;
    internal int Present;
    internal int Staff;
    internal long Room => Math.Max(0, (long)place.SoldierCapacity - place.Soldiers - place.Wounded -
        Incoming - IncomingWounded);
    internal int? Rival;
    internal long Cover, OtherCover;

    // A single departure can pin at most one threat. The two largest
    // independent responses suffice to price every candidate in constant time.
    internal void Watch(int id, long troops)
    {
        if (troops <= Cover) { OtherCover = Math.Max(OtherCover, troops); return; }
        OtherCover = Cover;
        Cover = troops;
        Rival = id;
    }

    internal long Hold(int? target = null)
    {
        long hold = Reserve + (target is not null && target == ThreatId ? 0 : Protected);
        long counter = target is not null && target == Rival ? Math.Max(MinimumAttack(Place), OtherCover) : Cover;
        return Math.Max(hold, counter);
    }
}

internal sealed record Overview(Dictionary<int, Post> Homes, Dictionary<int, long> Committed);

internal sealed record ReliefNeed(SettlementState Place, long Shortage, long Space, bool Urgent);
