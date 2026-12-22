using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

internal sealed class GarrisonIntel(CorpsForces forces)
{
    private Dictionary<int, Garrison>? observed;

    internal void Invalidate(MilitaryChanges changes)
    {
        if (changes.Officers || changes.Places || changes.Treasures || changes.Forces || changes.Tasks) observed = null;
    }

    private sealed class Garrison
    {
        internal readonly List<OfficerState> Officers = [];
        internal (long Wave, uint Column)? Command;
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

    // Use the public march formation for both immediate interception and a counterattack.
    // The strongest column may intercept even if it cannot launch an independent offensive.
    internal (long Wave, uint Column) Commandable(SettlementState place, (int Land, int? Naval) march)
    {
        var garrison = Observe(place);
        if (garrison.Officers.Count < 2) return default;
        if (garrison.Command is { } cached) return cached;
        var force = forces.World.Forces.First(f => f.Id == place.OwnerId);
        if (!forces.CanSelect(force, march)) return default;
        List<uint>? columns = force.IsBarbarian ? [] : null;
        int present = 0;
        uint limit = forces.FormationCapacity(march);
        uint least = uint.MaxValue, best = 0;
        long total = 0;
        foreach (var person in garrison.Officers)
        {
            if (force.Id == forces.Owner && forces.Travelers.Contains(person.Id)) continue;
            present++;
            uint column = Math.Min(limit, CommanderCapacity.Read(force, person, forces.Governance));
            best = Math.Max(best, column);
            if (column < MinimumAttack(place)) column = 0;
            columns?.Add(column);
            total += column;
            least = Math.Min(least, column);
        }
        // The least costly resident stays. A barbarian offensive has fewer order slots.
        if (present < 2) return default;
        long wave = columns is null ? total - least :
            columns.OrderDescending().Take(Math.Min(BarbarianWaveSize, present - 1)).Sum(c => (long)c);
        garrison.Command = (wave, best);
        return (wave, best);
    }

    internal CombatStrength Strength(SettlementState place) =>
        new(place.Soldiers, place.Morale, ResidentLeadership(place), 1, 10);

    internal int ResidentLeadership(SettlementState target)
    {
        var garrison = Observe(target);
        if (garrison.Leadership is int known) return known;
        int best = 0;
        foreach (var person in garrison.Officers)
            if (target.OwnerId != forces.Owner || !forces.Travelers.Contains(person.Id))
                best = Math.Max(best, forces.Ability(person).Leadership);
        garrison.Leadership = best;
        return best;
    }
}
