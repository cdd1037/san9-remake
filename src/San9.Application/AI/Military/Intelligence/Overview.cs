using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal readonly record struct Flanks(bool Frontier, int? Rival, long Strongest, long Second);

internal sealed class Post(SettlementState place, BattlefieldAssessment battlefield)
{
    internal SettlementState Place => place;
    internal long Threat;
    internal ReliefNeed? Relief;
    internal bool ReliefChecked;
    internal long Reserve;
    internal long Protected;
    internal int? ThreatId;
    internal int? Defends;
    internal bool SharedReserve;
    internal bool ProtectsUrgent;
    internal bool Covers(int? target, bool urgent) => target is not null &&
        (!SharedReserve && Defends == target || urgent && !ProtectsUrgent);
    internal int? CommanderId;
    // Lower bound for next turn if this post continues to rest. Never spend it now.
    internal uint Recovery;
    internal long Incoming;
    internal long IncomingWounded;
    internal int Present;
    internal int Staff;
    internal long Room => Math.Max(0, (long)place.SoldierCapacity - place.Soldiers - place.Wounded -
        Incoming - IncomingWounded);
    private Flanks flanks;
    private long surveyed = long.MaxValue;

    // Checking for a shortage only needs threats larger than the current garrison.
    // Price smaller threats as well if the post considers sending troops out.
    private Flanks Survey(long covered)
    {
        if (covered < surveyed)
        {
            flanks = battlefield.SurveyFront(place, covered);
            surveyed = covered;
        }
        return flanks;
    }

    internal Flanks Exposure => Survey(place.Soldiers);
    internal bool Frontier => Survey(Reserve).Frontier;
    internal long LocalGuard => Math.Max(Reserve, Survey(Reserve).Strongest);

    internal long Hold(int? target = null)
    {
        var flank = Survey(Reserve);
        long counter = target is not null && target == flank.Rival
            ? Math.Max(MinimumAttack(Place), flank.Second) : flank.Strongest;
        long local = Math.Max(Reserve, counter);
        if (target is not null && target == ThreatId) return local;
        // Another post's reserve must still be able to leave after our own defense is covered.
        return Defends.HasValue ? local + Protected : Math.Max(local, Reserve + Protected);
    }
}

internal sealed record Overview(Dictionary<int, Post> Homes, Dictionary<int, long> Committed);

internal readonly record struct ReliefStrength(long Garrison, long Field)
{
    // Interceptors can offset attackers but cannot replace troops needed inside the walls.
    internal long Shortage(long attackers, long garrisonFloor = 0) =>
        Math.Max(0, Math.Max(garrisonFloor, attackers - Field) - Garrison);
}

internal sealed record ReliefNeed(SettlementState Place, long Shortage, long Space, bool Urgent, int Deadline);
