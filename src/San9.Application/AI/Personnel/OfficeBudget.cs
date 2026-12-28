using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI.Personnel;

/// <summary>Per-payday room for raises in one corps, before any changes in this batch.</summary>
internal sealed class OfficeBudget
{
    private readonly Dictionary<int, int> current;
    private readonly long headroom;

    internal OfficeBudget(CorpsState corps, OfficerState[] roster, GovernanceRulebook rules, int paydays)
    {
        current = roster.ToDictionary(p => p.Id, p => p.OfficeId is int id ? rules.Offices[id].Salary : 1);
        headroom = Math.Max(0, corps.Treasury.Money / paydays - current.Values.Sum(v => (long)v));
    }

    internal bool TryFund(IReadOnlyList<OfficeChange> changes, Dictionary<int, int> limits, out int? keep)
    {
        keep = null;
        var local = changes.Where(c => current.ContainsKey(c.OfficerId)).ToArray();
        long room = headroom;
        foreach (var c in local) room += Math.Max(0, current[c.OfficerId] - c.Salary);

        // Losing a zero-pay title costs one. Account for that before discretionary raises.
        var raises = local.Where(c => c.Salary > current[c.OfficerId])
            .OrderByDescending(c => c.Office is null)
            .ThenByDescending(c => c.Office?.FillBeforeOrdinaryOffices)
            .ThenByDescending(c => c.Office?.AppointmentGroup == OfficeAppointmentGroup.Military)
            .ThenByDescending(c => c.Office?.GovernorPriority);
        bool fits = true;
        foreach (var c in raises)
        {
            int previous = current[c.OfficerId];
            int extra = c.Salary - previous;
            if (extra <= room)
            {
                room -= extra;
                continue;
            }
            if (c.Office is null)
            {
                keep = c.OfficerId;
                return false;
            }
            // Each retry strictly lowers at least one ceiling, leaving cheaper titles available.
            limits[c.OfficerId] = checked((int)(previous + room));
            fits = false;
        }
        return fits;
    }
}
