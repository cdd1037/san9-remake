using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed class Post(SettlementState place)
    {
        internal SettlementState Place => place;
        internal long Threat;
        internal ReliefNeed? Relief;
        internal bool ReliefChecked;
        internal long Reserve;
        internal long Protected;
        internal long Guard => Protected == 0 ? 0 : Reserve + Protected;
        internal int? ThreatId;
        internal int? Defends;
        internal bool ProtectsUrgent;
        internal bool Covers(int? target, bool urgent) => target is not null &&
            (Defends == target || urgent && !ProtectsUrgent);
        internal int? CommanderId;
        internal long Incoming;
        internal long IncomingWounded;
        internal long FieldCredit;
        internal int Present;
        internal int Staff;
        internal long Room => Math.Max(0, (long)place.SoldierCapacity - place.Soldiers - place.Wounded -
            Incoming - IncomingWounded);
        internal int? Rival;
        internal long Cover, OtherCover;

        // A single departure can pin at most one threat. The two largest
        // independent responses suffice to price every candidate in constant time.
        internal void Watch(int id, long troops)
        {
            if (troops <= Cover) { OtherCover = Math.Max(OtherCover, troops); return; }
            OtherCover = Cover;
            Cover = troops;
            Rival = id;
        }

        internal long Hold(int? target = null)
        {
            long hold = Reserve + (target is not null && target == ThreatId ? 0 : Protected);
            long counter = target is not null && target == Rival ? Math.Max(MinimumAttack(Place), OtherCover) : Cover;
            return Math.Max(hold, counter);
        }
    }

    private sealed record Overview(Dictionary<int, Post> Homes, Dictionary<int, long> Committed);

    private sealed class Garrison
    {
        internal readonly List<OfficerState> Officers = [];
        internal long? Wave;
        internal long Best;
        internal int? Leadership;
    }

    private Dictionary<int, Garrison>? observed;

    // Query only relevant posts. Another country's private tasks and resources
    // are not inputs. A nominal garrison is not a fully commandable field army.
    private Garrison Observe(SettlementState place)
    {
        Refresh();
        observed ??= [];
        if (observed.TryGetValue(place.Id, out var known)) return known;
        var garrison = new Garrison();
        if (place.OwnerId is int owner)
            foreach (var person in World.Officers)
                if (person.SettlementId == place.Id && person.OwnerId == owner && person.UnitId is null &&
                    person.IsServing && !person.IsDormant) garrison.Officers.Add(person);
        return observed[place.Id] = garrison;
    }

    private long Commandable(SettlementState place, ForceState force, bool single = false)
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
                uint capacity = CommanderCapacity.Read(force, person, Governance);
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

    private Overview? overview;
    private Overview Holdings
    {
        get
        {
            Refresh();
            return overview ??= ReadHoldings();
        }
    }

    // One ledger for defense, staging and supply. Arrivals occupy space regardless
    // of ETA. Only the consumer with a real deadline may count them in a battle.
    private Overview ReadHoldings()
    {
        int owner = Owner;
        var homes = new Dictionary<int, Post>();
        foreach (var place in World.Settlements)
        {
            if (place.OwnerId != owner || !CanReceive(place)) continue;
            long threat = 0;
            foreach (var unit in Pressure(place.Id, Advanced)) threat += unit.Soldiers;
            long hold = threat > 0 && threat >= place.Soldiers ? place.Soldiers :
                Math.Max(Fortified(place) ? 10000L : 0, threat * 2 / 3);
            homes.Add(place.Id, new(place) { Threat = threat, Reserve = hold });
        }

        var attacks = new Dictionary<int, long>();
        var arrivals = new Dictionary<int, Post>();
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != owner || !FieldUnit(unit) || unit.EffectiveOrder is not { } order) continue;
            if (order.Kind == MilitaryOrderKind.AttackSettlement && Active(unit) && order.SettlementId is int target)
                attacks[target] = attacks.GetValueOrDefault(target) + unit.Soldiers;
            if (order.Kind is MilitaryOrderKind.Transport or MilitaryOrderKind.Return &&
                order.SettlementId is int id && homes.TryGetValue(id, out var receiver))
            {
                receiver.Incoming += unit.Soldiers;
                receiver.IncomingWounded += unit.Wounded;
                if (order.Kind == MilitaryOrderKind.Return || order.StationOfficers) arrivals.Add(unit.Id, receiver);
            }
            if (order.Kind == MilitaryOrderKind.Transport || order.Construction is { } plan &&
                Policy.OrdinaryFacilityIds.Contains(plan.FacilityTypeId)) continue;
            if (unit.ServicePlaceId is int service && homes.TryGetValue(service, out var origin))
                origin.FieldCredit += ((long)unit.Soldiers + unit.Wounded) / 2;
        }

        var traveling = Travelers;
        foreach (var officer in World.Officers)
        {
            if (officer.OwnerId != owner || !officer.IsServing || officer.IsDormant) continue;
            if (officer.UnitId is int unit)
            {
                if (arrivals.TryGetValue(unit, out var receiver)) receiver.Staff++;
            }
            else if (officer.SettlementId is int home && homes.TryGetValue(home, out var post))
            {
                post.Staff++;
                if (!traveling.Contains(officer.Id)) post.Present++;
            }
        }
        return new(homes, attacks);
    }
}
