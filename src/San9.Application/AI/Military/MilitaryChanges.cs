using San9.Core.Simulation;

namespace San9.Application.AI.Military;

/// <summary>Compare immutable inputs once per revision. Each query owns its cache and invalidation policy.</summary>
internal readonly struct MilitaryChanges
{
    internal bool Places { get; }
    internal bool Units { get; }
    internal bool Officers { get; }
    internal bool Corps { get; }
    internal bool Tasks { get; }
    internal bool Treasures { get; }
    internal bool Forces { get; }
    internal bool Diplomacy { get; }
    internal bool Owner { get; }
    internal bool Routes => Places || Units || Diplomacy || Owner;
    internal bool Holdings => Places || Units || Diplomacy || Officers || Corps || Tasks;

    internal MilitaryChanges(WorldSnapshot before, WorldSnapshot after, int corpsId)
    {
        Places = before.Settlements != after.Settlements;
        Units = before.Units != after.Units;
        Officers = before.Officers != after.Officers;
        Corps = before.Corps != after.Corps;
        Tasks = before.Simulation.Tasks != after.Simulation.Tasks;
        Treasures = before.Treasures != after.Treasures;
        Forces = before.Forces != after.Forces;
        Diplomacy = Forces || before.Relations != after.Relations ||
            before.Simulation.Alliance != after.Simulation.Alliance ||
            before.Simulation.AttackRequests != after.Simulation.AttackRequests;
        Owner = Corps && OwnerOf(before, corpsId) != OwnerOf(after, corpsId);
    }

    private static int OwnerOf(WorldSnapshot world, int corpsId)
    {
        var corps = world.Corps;
        for (int i = 0; i < corps.Count; i++)
            if (corps[i].Id == corpsId) return corps[i].OwnerId;
        throw new InvalidOperationException("Missing planning corps.");
    }
}
