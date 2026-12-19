using System.Collections.Immutable;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Planning;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private sealed class Station(SettlementState place, long quota, (int Minimum, bool Commanders) need)
    {
        internal SettlementState Place => place;
        internal int Id => place.Id;
        internal int Present;
        internal int Assigned;
        internal bool Release;
        internal int Minimum = need.Minimum;
        private long Required => Release ? 0 : Math.Max(quota, Minimum);
        internal long Surplus => Present - Required;
        internal long Deficit => Required - Assigned;
        internal bool EmptyCity => place.Kind == SettlementKind.City && Assigned == 0;
        internal bool NeedsCommander => need.Commanders && Assigned < Minimum;
    }

    private void MoveOfficers(int limit, IReadOnlyDictionary<int, long> quotas, MilitaryPriorities priorities,
        BattlefieldAssessment? intel, IReadOnlySet<int>? emptied, Func<GameCommand?, bool> send)
    {
        var posts = Places.Where(p => emptied is null || emptied.Contains(p.Id)).ToDictionary(s => s.Id,
            s => new Station(s, quotas.GetValueOrDefault(s.Id), priorities.StaffingAt(s.Id)));
        // Entering a journey already updates the service place. It fills a
        // vacancy, but only a resident can be taken from a source.
        var traveling = Staffing.Traveling(World);
        foreach (var officer in Own)
        {
            if (officer.UnitId is not null || officer.SettlementId is not int at || !posts.TryGetValue(at, out var post)) continue;
            post.Assigned++;
            if (!traveling.Contains(officer.Id)) post.Present++;
        }
        foreach (var post in posts.Values)
        {
            if (post.Place is not { Kind: SettlementKind.Facility, Soldiers: 0 } ||
                post.Present == 0 && post.Deficit <= 0 ||
                priorities.Campaigns.Any(c => c.CorpsId == corpsId && c.BaseId == post.Id && c.Preparing)) continue;
            // A defense request alone cannot give an officer troops. Timely relief
            // can retain a resident without requesting another one for an empty post.
            post.Release = !(intel?.ExpectsGarrison(post.Place) ?? post.Place.Wounded > 0);
            if (post.Release) post.Minimum = 0;
            else if (post.Present > 0) post.Minimum = Math.Max(1, post.Minimum);
        }
        var donors = posts.Values.Where(p => (p.Surplus > 0 || p.Present > 1) && engine.CanStartSettlementWork(p.Id)).ToArray();
        if (donors.Length == 0) return;
        var protectedOfficers = (priorities.Defenses ?? []).Select(d => d.CommanderId).OfType<int>().ToHashSet();
        var vacancies = posts.Values.Where(p => p.Deficit > 0)
            .OrderByDescending(p => p.EmptyCity).ThenByDescending(p => priorities.At(p.Id))
            .ThenByDescending(p => p.Deficit).Take(emptied is null ? limit : 0);
        foreach (var target in vacancies)
        {
            limit--;
            var free = Own.Where(p => Available(p) && !protectedOfficers.Contains(p.Id)).ToLookup(p => p.SettlementId!.Value);
            var sources = donors.Where(p => p != target && free.Contains(p.Id) && engine.CanStartSettlementWork(p.Id));
            var selected = SelectTransfer(target, sources, free);
            if (selected.IsEmpty) { send(null); continue; }
            var source = posts[selected[0].SettlementId!.Value];
            var command = Command((id, f, seq) => new MoveOfficersCommand(id, f, seq,
                selected.Select(p => p.Id).ToImmutableArray(), target.Id));
            if (!send(command)) continue;
            source.Present -= selected.Length;
            source.Assigned -= selected.Length;
            target.Assigned += selected.Length;
        }

        // No vacancy is required to leave a post without troops. Re-read availability
        // after regular transfers so nobody is dispatched twice.
        if (limit == 0 || !donors.Any(p => p.Release && p.Present > 0)) return;
        var cities = Places.Where(p => p.Kind == SettlementKind.City && engine.CanStartSettlementWork(p.Id) &&
            (intel is null || !intel.IsAttackDestination(p.Id) && intel.Pressure(p.Id).Length == 0)).ToArray();
        if (cities.Length == 0) return;
        foreach (var source in donors.Where(p => p.Release && p.Present > 0))
        {
            var people = Own.Where(p => p.SettlementId == source.Id && Available(p) && !protectedOfficers.Contains(p.Id))
                .Select(p => p.Id).ToArray();
            if (people.Length == 0) continue;
            var city = cities.MinBy(p => geography.JourneyDays(source.Place, p))!;
            foreach (var group in people.Chunk(10))
            {
                send(Command((id, f, seq) => new MoveOfficersCommand(id, f, seq, [.. group], city.Id)));
                if (--limit == 0) return;
            }
        }
    }

    private ImmutableArray<OfficerState> SelectTransfer(Station target, IEnumerable<Station> sources,
        ILookup<int, OfficerState> free)
    {
        // A campaign may borrow beyond a routine quota. Never fall back to a
        // quota move that takes the only commander of another front.
        if (target.NeedsCommander && !target.EmptyCity)
        {
            var donors = sources.Where(p => p.Minimum == 0 && !World.Units.Any(u => u.OwnerId != Owner &&
                    u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order && order.SettlementId == p.Id))
                .Select(p => (p.Place, free[p.Id].ToArray()));
            return Staffing.TransferTo(target.Place, Corps.LeaderId, geography, donors, Capacity)
                is { } officer ? [officer] : [];
        }

        var origin = sources.Where(p => p.Surplus > 0).MaxBy(p => p.Surplus);
        bool emergency = origin is null && target.EmptyCity;
        if (emergency) origin = sources.Where(p => p.Present > Math.Max(1, p.Minimum)).MaxBy(p => p.Present);
        if (origin is null) return [];
        int count = emergency ? 1 : (int)Math.Min(10, Math.Min(origin.Surplus, target.Deficit));
        return OrderForStation(free[origin.Id], origin.Id, target, emergency).Take(count).ToImmutableArray();
    }

    private uint Capacity(OfficerState p)
    {
        var force = Force;
        return CommanderCapacity.Read(p.Id == force.LeaderId,
            force.RankId is int rank ? content.Information.Ranks.FirstOrDefault(r => r.Id == rank)?.CommandCapacity : null,
            content.Information.Offices.FirstOrDefault(o => o.Id == p.OfficeId)?.CommandCapacity);
    }

    private IEnumerable<OfficerState> OrderForStation(IEnumerable<OfficerState> people, int source, Station target, bool emergency)
    {
        bool frontier = geography.Priority(target.Id, Owner);
        long Score(OfficerState p) => frontier && target.Place.Kind != SettlementKind.City ? Ability(p).War - Ability(p).Politics + 115L :
            !frontier && target.Place.Kind == SettlementKind.City ? Capacity(p) + Ability(p).War - Ability(p).Politics + 115 :
            Capacity(p) + Maximum(Ability(p));
        people = geography.Priority(source, Owner) ? people.OrderBy(p => Sum(Ability(p))) : people.OrderByDescending(p => Sum(Ability(p)));
        if (emergency)
            return people.OrderByDescending(p => -(content.Information.Offices.FirstOrDefault(o => o.Id == p.OfficeId)?.GovernorPriority ?? 0)
                + 2L * Ability(p).Politics - Ability(p).War);
        if (target.Minimum > 1)
            return people.OrderByDescending(Capacity).ThenByDescending(p => Ability(p).Leadership);
        return frontier ? people.OrderByDescending(Score) : people.OrderBy(Score);
    }
}
