using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

internal sealed record OfficerMembership(
    ImmutableDictionary<int, ImmutableSortedSet<int>> Settlements,
    ImmutableDictionary<int, ImmutableSortedSet<int>> Units)
{
    internal static OfficerMembership Empty { get; } = new(
        ImmutableDictionary<int, ImmutableSortedSet<int>>.Empty,
        ImmutableDictionary<int, ImmutableSortedSet<int>>.Empty);

    internal static OfficerMembership Create(IEnumerable<OfficerState> officers)
    {
        var membership = Empty;
        foreach (var officer in officers)
            membership = membership.Update(officer.Id, null, officer.SettlementId, null, officer.UnitId);
        return membership;
    }

    internal OfficerMembership Add(OfficerState current) =>
        Update(current.Id, null, current.SettlementId, null, current.UnitId);

    internal OfficerMembership Update(OfficerState previous, OfficerState current) => Update(
        current.Id,
        previous.IsDormant ? null : previous.SettlementId, current.IsDormant ? null : current.SettlementId,
        previous.IsDormant ? null : previous.UnitId, current.IsDormant ? null : current.UnitId);

    private OfficerMembership Update(int officer, int? previousPlace, int? place, int? previousUnit, int? unit) =>
        previousPlace == place && previousUnit == unit ? this :
            new(UpdateIndex(Settlements, officer, previousPlace, place), UpdateIndex(Units, officer, previousUnit, unit));

    private static ImmutableDictionary<int, ImmutableSortedSet<int>> UpdateIndex(
        ImmutableDictionary<int, ImmutableSortedSet<int>> index, int officer, int? previous, int? current)
    {
        if (previous == current) return index;
        if (previous is int old)
        {
            var remaining = index[old].Remove(officer);
            index = remaining.IsEmpty ? index.Remove(old) : index.SetItem(old, remaining);
        }
        return current is int next
            ? index.SetItem(next, (index.GetValueOrDefault(next) ?? ImmutableSortedSet<int>.Empty).Add(officer))
            : index;
    }
}
