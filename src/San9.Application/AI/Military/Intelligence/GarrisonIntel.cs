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
            // Use the same first-wave limit and leave one resident as for our own attacks.
            int count = Math.Min(MaximumWaveSize, garrison.Officers.Count - 1);
            Span<uint> largest = stackalloc uint[MaximumWaveSize];
            largest.Clear();
            foreach (var person in garrison.Officers)
            {
                uint capacity = CommanderCapacity.Read(force, person, forces.Governance);
                for (int i = 0; i < count; i++)
                    if (capacity > largest[i]) (capacity, largest[i]) = (largest[i], capacity);
            }
            garrison.Best = largest[0];
            long total = 0;
            for (int i = 0; i < count; i++) total += largest[i];
            garrison.Wave = total;
        }
        return single ? garrison.Best : garrison.Wave.Value;
    }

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
