using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public enum CompensationKind { Free, Prisoner, Money, Treasure, Refuse }

public sealed record CompensationOffer(
    [property: JsonRequired] CompensationKind Kind,
    [property: JsonRequired] uint Money,
    [property: JsonRequired] int? PrisonerId,
    [property: JsonRequired] int? TreasureId)
{
    [JsonIgnore] public bool IsValid => Kind switch
    {
        CompensationKind.Free or CompensationKind.Refuse => Money == 0 && PrisonerId is null && TreasureId is null,
        CompensationKind.Prisoner => Money == 0 && PrisonerId is >= 0 && TreasureId is null,
        CompensationKind.Money => Money is > 0 and <= 1000000 && PrisonerId is null && TreasureId is null,
        CompensationKind.Treasure => Money == 0 && PrisonerId is null && TreasureId is >= 0,
        _ => false
    };
}

internal static class PrisonerCompensation
{
    internal static int? Captor(WorldMutation world, OfficerState person) => person.Status != OfficerStatus.Captive ? null :
        person.SettlementId is int place && world.Settlements.TryGetValue(place, out var settlement) ? settlement.OwnerId :
        person.UnitId is int unitId && world.Units.TryGetValue(unitId, out var unit) ? unit.OwnerId : null;

    internal static bool IsHeld(WorldMutation world, int personId, int allegiance, int captor) =>
        allegiance != captor && world.Officers.TryGetValue(personId, out var person) && person.OwnerId == allegiance &&
        Captor(world, person) == captor;

    internal static int? ExchangeCandidate(WorldMutation world, int requester, int target) =>
        ExchangeCandidates(world, requester, target).FirstOrDefault()?.Id;

    private static IEnumerable<OfficerState> ExchangeCandidates(WorldMutation world, int requester, int target) =>
        world.Officers.Values.Where(p => IsHeld(world, p.Id, target, requester))
            .OrderByDescending(p => Total(world.Abilities(p))).ThenBy(p => p.Id);

    private static long Total(OfficerAbilities value) => (long)value.War + value.Intelligence + value.Politics + value.Leadership;

    // Temporary injury and transferable equipment should not devalue a long-term recruit.
    private static long ExchangeValue(OfficerState person)
    {
        var a = person.BaseAbilities;
        int best = Math.Max(Math.Max(a.War, a.Leadership), Math.Max(a.Intelligence, a.Politics));
        return (4L * best + Total(a)) / 8 + Math.Min(5, person.LearnedTactics.Count / 2)
            + Math.Min(5, person.TacticProficiencies.Max() / 200);
    }

    internal static bool AcceptExchange(OfficerState recover, OfficerState release) =>
        ExchangeValue(recover) * 5 >= ExchangeValue(release) * 4;

    internal static uint Value(WorldMutation world, int requester, int envoy, int target, int prisoner) =>
        DiplomacyMath.PrisonerCompensation(world.Abilities(world.Officers[prisoner]),
            world.Abilities(world.Officers[envoy]).Politics, MilitaryDiplomacy.Relation(world, requester, target));

    internal static CompensationOffer Quote(WorldMutation world, int requester, int envoy, int target, int prisoner,
        SimulationRules rules)
    {
        var refused = new CompensationOffer(CompensationKind.Refuse, 0, null, null);
        if (!IsHeld(world, prisoner, requester, target) || !world.Forces.TryGetValue(requester, out var source) || source.IsEliminated ||
            !world.Forces.TryGetValue(target, out var other) || other.IsEliminated ||
            !world.Officers.TryGetValue(envoy, out var actor) || !actor.IsServing || actor.OwnerId != requester)
            return refused;
        var requested = world.Officers[prisoner];
        bool hasExchange = false;
        foreach (var candidate in ExchangeCandidates(world, requester, target))
        {
            hasExchange = true;
            if (AcceptExchange(candidate, requested) && AcceptExchange(requested, candidate))
                return new(CompensationKind.Prisoner, 0, candidate.Id, null);
        }
        if (!hasExchange && MilitaryDiplomacy.Relation(world, requester, target) >= 80)
            return new(CompensationKind.Free, 0, null, null);
        return PaymentQuote(world, requester, envoy, target, prisoner, rules);
    }

    private static CompensationOffer PaymentQuote(WorldMutation world, int requester, int envoy, int target, int prisoner,
        SimulationRules rules)
    {
        uint amount = Value(world, requester, envoy, target, prisoner);
        if (DiplomacyMath.CanQuotePrisonerRansom(ResourceAccounts.Root(world, requester).Treasury.Money, amount))
            return new(CompensationKind.Money, amount, null, null);
        return DiplomacySettlement.TreasureQuote(world, requester, target, rules);
    }
}
