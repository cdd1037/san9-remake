using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class GarrisonIntel(CorpsForces forces)
{
    private Dictionary<int, Garrison>? observed;

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Officers || changes.Places || changes.Treasures || changes.Forces) observed = null;
    }

    private sealed class Garrison
    {
        internal readonly List<OfficerState> Officers = [];
        internal long? Wave;
        internal long Best;
        internal int? Leadership;
    }

    // Query only relevant posts. Another country's private tasks and resources
    // are not inputs. A nominal garrison is not a fully commandable field army.
    internal IReadOnlyList<OfficerState> Residents(SettlementState place) => Observe(place).Officers;

    private Garrison Observe(SettlementState place)
    {
        observed ??= [];
        if (observed.TryGetValue(place.Id, out var known)) return known;
        var garrison = new Garrison();
        if (place.OwnerId is int owner)
            foreach (var person in forces.World.Officers)
                if (person.SettlementId == place.Id && person.OwnerId == owner && person.UnitId is null &&
                    person.IsServing && !person.IsDormant) garrison.Officers.Add(person);
        return observed[place.Id] = garrison;
    }

    internal long Commandable(SettlementState place, ForceState force, bool single = false)
    {
        var garrison = Observe(place);
        if (garrison.Officers.Count < 2) return 0;
        if (garrison.Wave is null)
        {
            // Only public capacities are visible. Leave the least costly resident behind.
            uint least = uint.MaxValue;
            long total = 0;
            foreach (var person in garrison.Officers)
            {
                uint capacity = CommanderCapacity.Read(force, person, forces.Governance);
                total += capacity;
                least = Math.Min(least, capacity);
                garrison.Best = Math.Max(garrison.Best, capacity);
            }
            garrison.Wave = force.IsBarbarian ? Largest(garrison, force, BarbarianWaveSize) : total - least;
        }
        return single ? garrison.Best : garrison.Wave.Value;
    }

    // Routine supply has no objective to justify mobilizing an entire city.
    internal long RoutineStaging(SettlementState place) => Largest(Observe(place), forces.Force, 5);

    private long Largest(Garrison garrison, ForceState force, int teams) =>
        garrison.Officers.Select(p => CommanderCapacity.Read(force, p, forces.Governance))
            .OrderDescending().Take(Math.Min(teams, garrison.Officers.Count - 1)).Sum(c => (long)c);

    internal int ResidentLeadership(SettlementState target)
    {
        var garrison = Observe(target);
        if (garrison.Leadership is int known) return known;
        int best = 0;
        foreach (var p in garrison.Officers) best = Math.Max(best, forces.Ability(p).Leadership);
        garrison.Leadership = best;
        return best;
    }
}
