using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Strategy;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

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
    internal long Committed;

    // An optimistic bid charges time only. A concrete plan also ties down the
    // allocated troops until contact, including during a move to a forward post.
    // Temporarily unavailable troops cost one quarter of a permanent loss.
    internal long AfterDays(int days, long soldiers = 0) =>
        Value - 350L * days - (soldiers - TimelyStrength(soldiers, days)) / 4;

    // Expansion can justify a costly siege. An independent raid must pay for
    // itself before committing troops that could still be used next turn.
    internal bool Worthwhile(long score) =>
        score > 0 || Directed || Place.Kind == SettlementKind.City || Committed > 0;
}

internal sealed record Situation(Dictionary<int, Post> Posts, List<Objective> Goals);
