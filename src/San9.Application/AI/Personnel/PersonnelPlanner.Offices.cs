using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private AssignOfficesCommand? Offices(AiState state)
    {
        if (Ruler is null) return null;
        var people = Subordinates().ToArray();
        if (people.Length == 0) return null;
        var available = engine.GetAvailableOffices(Owner).Select(o => o.OfficeId).ToHashSet();
        if (available.Count == 0 && people.All(p => p.OfficeId is null)) return null;

        var slots = content.Information.Offices.Where(o => available.Contains(o.Id))
            .OrderByDescending(o => o.GovernorPriority).ToArray();
        var holdings = World.Treasures.ToLookup(t => t.HolderId);
        var ratings = people.ToDictionary(p => p.Id, p =>
            engine.EvaluateOfficerAbilities(p with { Injury = 0, OfficeId = null }, holdings[p.Id]));
        var needed = CommandNeeds(state);
        var paydays = EconomicAccount.Paydays(World.Clock, World.Simulation.Started);
        var budgets = new List<OfficeBudget>();
        foreach (var corps in World.Corps.Where(c => c.OwnerId == Owner))
        {
            var roster = EconomicAccount.PaidOfficers(World, corps).ToArray();
            AddFrontierCommanders(needed, corps, roster, ratings);
            budgets.Add(new(corps, roster, governance, paydays));
        }

        var candidates = people.Select(p => new OfficeCandidate(p, ratings[p.Id], ServiceYears(p), needed.Contains(p.Id))).ToArray();
        var limits = new Dictionary<int, int>();
        while (candidates.Length > 0)
        {
            var plan = new OfficeAllocation(candidates, limits);
            var changes = plan.Assign(slots, Own);
            if (changes.Count == 0) return null;

            // Retry cheaper posts first. Freezing a person or a unit changes the savings available to everyone else.
            bool fits = true;
            foreach (var budget in budgets)
            {
                if (budget.TryFund(changes, limits, out var keep)) continue;
                fits = false;
                if (keep is null) continue;
                candidates = candidates.Where(c => c.Person.Id != keep).ToArray();
                limits.Clear();
                break;
            }
            if (!fits) continue;

            var assignments = changes.Select(c => new OfficeAssignment(c.OfficerId, c.Office?.Id)).ToImmutableArray();
            var command = Command((id, f, seq) => new AssignOfficesCommand(id, f, seq, assignments));
            var rejection = engine.GetPreparationEligibility(context, command, out var blocked);
            if (rejection == CommandRejection.None) return command;
            if (blocked is not int unit) return null;
            candidates = candidates.Where(c => c.Person.UnitId != unit).ToArray();
            limits.Clear();
        }
        return null;
    }

    private HashSet<int> CommandNeeds(AiState state)
    {
        const int ordinaryCapacity = 10000;
        var needed = World.Units.Where(u => u.OwnerId == Owner && u.Soldiers > ordinaryCapacity)
            .Select(u => u.CommanderId).OfType<int>().ToHashSet();
        foreach (var campaign in state.Campaigns.Where(c => c.ForceId == Owner))
        {
            foreach (var reserve in campaign.Reserves.Where(r => r.Soldiers > ordinaryCapacity))
                needed.Add(reserve.CommanderId);
            foreach (var part in campaign.Pending.Where(p => p.Soldiers > ordinaryCapacity))
            {
                // A pending march records its crew, not a fixed commander. Include the ruler in the projection.
                var members = Own.Where(p => part.OfficerIds.Contains(p.Id));
                if (governance.SelectCommander(members, _abilities) is { } commander)
                    needed.Add(commander.Id);
            }
        }

        return needed;
    }

    private void AddFrontierCommanders(HashSet<int> needed, CorpsState corps, OfficerState[] roster,
        Dictionary<int, OfficerAbilities> ratings)
    {
        // Temporary absences must not shuffle offices. Use the corps roster including travelers and field staff.
        int fronts = World.Settlements.Count(s => BelongsToCorps(s, corps) && s.Kind == SettlementKind.City &&
            !s.IsDestroyed && !s.IsDormant && geography.HasFrontierInCity(s.Id, Owner));
        if (fronts == 0) return;
        var leaders = roster.Where(p => ratings.TryGetValue(p.Id, out var a) && a.Leadership >= OfficeCandidate.MinimumLeadership)
            .OrderByDescending(p => ratings[p.Id].Leadership).ThenByDescending(p => ratings[p.Id].War);
        needed.UnionWith(leaders.Take(fronts).Select(p => p.Id));
    }
}
