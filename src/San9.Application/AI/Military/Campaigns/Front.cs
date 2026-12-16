using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Strategy;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Campaigns;

// A front groups the approaches to one city district held by one opponent. A home may
// serve several fronts. Its troops are never added to a pooled, freely spendable balance.
internal sealed class Front(int district)
{
    internal int District => district;
    internal long Resistance;
}

internal sealed class Objective(SettlementState place, Front front, bool directed, Campaign? previous)
{
    internal SettlementState Place => place;
    internal Front Front => front;
    internal bool Directed => directed;
    internal Campaign? Previous => previous;
    internal readonly List<Post> Bases = [];
    internal long Value;
    internal long AfterDays(int days) => Value - TravelCost(days);
    internal static long TravelCost(int days) => 350L * days;
    internal long Committed;
    internal long Mobile;
}

internal sealed record Situation(Dictionary<int, Post> Posts, List<Objective> Goals);
