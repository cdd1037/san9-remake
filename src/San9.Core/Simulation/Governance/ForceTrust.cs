using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Total trust is derived from current ownership and assets, never from its previous value.</summary>
internal static class ForceTrust
{
    internal static int Calculate(WorldMutation world, EconomyRulebook rules, ForceState force)
    {
        long contribution = 0;
        foreach (var city in world.Settlements.Values)
            if (city.Kind == SettlementKind.City && city.OwnerId == force.Id)
                contribution += EconomyMath.TrustContribution(city.Population, city.DraftPopulation, city.PublicOrder);
        bool seal = rules.ImperialSealId is int item && world.Treasures.TryGetValue(item, out var treasure) &&
            force.LeaderId is not null && treasure.HolderId == force.LeaderId && treasure.HolderId is not null;
        return EconomyMath.TotalTrust(force.BaseTrust, contribution, seal, EmperorOwner(world, rules) == force.Id);
    }

    internal static int? EmperorOwner(WorldMutation world, EconomyRulebook rules) =>
        ImperialCourt.City(world, rules) is int city ? world.Settlements[city].OwnerId : null;

    internal static int? SealOwner(WorldMutation world, EconomyRulebook rules)
    {
        if (rules.ImperialSealId is not int item || !world.Treasures.TryGetValue(item, out var treasure) ||
            treasure.HolderId is not int holder) return null;
        foreach (var force in world.Forces.Values)
            if (!force.IsEliminated && force.LeaderId == holder) return force.Id;
        return null;
    }
}
