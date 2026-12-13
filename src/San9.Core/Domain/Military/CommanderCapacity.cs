namespace San9.Core.Domain;

public readonly record struct CommanderCapacityInput(bool Ruler, uint? RankCapacity, uint? OfficeCapacity,
    uint Baseline, uint Current);

/// <summary>Personal command limit; distinct from a formation's soldier storage capacity.</summary>
public static class CommanderCapacity
{
    public static uint Read(ForceState force, OfficerState? commander, GovernanceRulebook governance) =>
        commander is null ? 0 : Read(force.LeaderId == commander.Id,
            force.RankId is int rank && governance.RankCommandCapacities.TryGetValue(rank, out uint capacity) ? capacity : null,
            commander.OfficeId is int office ? governance.Offices[office].CommandCapacity : null);

    public static uint Read(bool ruler, uint? rankCapacity, uint? officeCapacity)
    {
        uint baseline = ruler ? rankCapacity ?? 20000u : officeCapacity ?? 10000u;
        uint capacity = baseline;
        if (RuleModifiers.Current is { } rules)
            foreach (var modify in rules.CommanderCapacity)
                capacity = modify(new(ruler, rankCapacity, officeCapacity, baseline, capacity));
        return capacity;
    }
}
