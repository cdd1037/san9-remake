using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private long Defense(SettlementState target, int deadline = ResponseDays)
    {
        long result = target.Soldiers;
        foreach (var unit in World.Units)
        {
            if (!FieldUnit(unit) || unit.OwnerId != target.OwnerId) continue;
            if (!unit.HasEnteredDailyCycle && unit.ServicePlaceId == target.Id ||
                Active(unit) && unit.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport } order &&
                order.SettlementId == target.Id && ArrivesWithin(unit, order, deadline))
                result += unit.Soldiers;
        }
        return result;
    }

    private readonly record struct AttackSupport(AssaultMix Mix, long Total)
    {
        internal long Own => Mix.Siege + Mix.Field;
    }

    private bool PartnersAgainst(SettlementState target, int force) => force == Owner ||
        Coalition(target) && World.Simulation.Alliance!.MemberForceIds.Contains(force) ||
        World.Simulation.AttackRequests.Any(r => r.RequestedForceId == force && r.TargetSettlementId == target.Id &&
            r.RequesterForceId == Owner && r.RemainingXun > 0);

    private AttackSupport Committed(SettlementState target, int days)
    {
        long total = 0;
        var mix = new AssaultMix();
        foreach (var unit in World.Units)
        {
            if (!Active(unit) || unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackSettlement } order ||
                order.SettlementId != target.Id) continue;
            if (!PartnersAgainst(target, unit.OwnerId) || !ArrivesWithin(unit, order, days)) continue;
            if (unit.OwnerId == Owner)
            {
                // Wounds indicate pressure, not an observed daily rate. Never discount marching units.
                long risk = target.Soldiers > 0 && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == target.Id
                    ? Math.Min(unit.Soldiers / 2, unit.Soldiers / 5L + unit.Wounded) : 0;
                mix = mix.Add(IsSiege(unit.FormationId), unit.Soldiers, risk);
            }
            total += unit.Soldiers;
        }
        return new(mix, total);
    }

    private bool Coalition(SettlementState target) => World.Simulation.Alliance is { } alliance &&
        alliance.MemberForceIds.Contains(Owner) && alliance.TargetForceId == target.OwnerId;
    private bool Aggressive => Force.LeaderId is int ruler && Policy.AggressiveRulerIds.Contains(ruler);

    private bool Strength(SettlementState target, AttackOrigin[] sources, OriginalAiGroup group,
        long defense, long committed, AssaultPolicy policy, bool preview)
    {
        if (committed >= 10000 && !sources.Any(s => Pressure(s.Place.Id).Length > 0)) return true;
        long usable = committed, soldiers = 0;
        // A thinly held neighboring city still ties down reserves. Its lone officer cannot lend troops.
        foreach (var place in WorkSources)
            if (place.Kind == SettlementKind.City && place.Soldiers < 10000 && place.Morale >= 90 &&
                People(place.Id).Length != 0 && Local(target.Id, place.Id))
                usable -= 10000 - place.Soldiers;
        foreach (var origin in sources)
        {
            long reserve = origin.Reserve;
            if (!preview && group == OriginalAiGroup.Favored && Fortified(origin.Place))
                foreach (var enemy in Related(origin.Place.Id))
                    if (enemy.Id != target.Id && enemy.Durability > 0 && enemy.Facility?.BuilderUnitId is null &&
                        enemy.OwnerId is int owner && StrategicOpponent(owner) && !Obstacle(enemy))
                        reserve = Math.Max(reserve, enemy.Soldiers / 2);
            soldiers += origin.Place.Soldiers;
            usable += origin.Place.Soldiers - reserve;
        }
        if (usable > defense * policy.AdvantagePercent / 100) return true;
        if (group != OriginalAiGroup.ReducedActivity || soldiers < 70000 || Coalition(target) || Aggressive) return false;
        int ambition = Force.LeaderId is int ruler ? engine.GetOfficer(ruler)?.Ambition ?? 0 : 0;
        return preview || random.Percent(ambition + 5);
    }

    private sealed class AttackSource(AttackOrigin origin, int days, MarchRisk? risk)
    {
        internal AttackOrigin Origin => origin;
        internal int Days => days;
        internal MarchRisk? Risk => risk;
        internal long Value(long available)
        {
            if (risk is null) return available * 20 / (20L + days);
            long remaining = Math.Max(0, available - risk.Loss);
            long guard = risk.Opposition;
            long percent = available * 100 / (available + guard);
            return remaining * 20 / (20L + days) * percent / 100;
        }
        internal long Remaining { get; set; } = origin.Place.Soldiers;
        internal int Teams { get; set; }
    }

    private readonly record struct Allocation(AttackSource Source, uint Soldiers);

    // At most five passes over the reachable sources. Avoid searching combinations of officers or orders.
    private List<Allocation> Allocate(List<AttackSource> sources, long demand, long required)
    {
        var output = new List<Allocation>();
        int slots = Math.Min(MaximumWaveSize, limit - attempts);
        long taken = 0;
        while (output.Count < slots && (output.Count == 0 || taken <= demand || taken < required))
        {
            AttackSource? best = null;
            long score = -1;
            uint amount = 0;
            foreach (var source in sources)
            {
                var origin = source.Origin;
                if (source.Teams >= origin.Officers.Length - 1) continue;
                long available = Math.Min(source.Remaining - origin.Reserve, Capacity(origin.Officers[source.Teams]));
                if (available < MinimumAttack(origin.Place)) continue;
                long value = source.Value(available);
                if (value <= score) continue;
                best = source;
                score = value;
                amount = (uint)available;
            }
            if (best is null) break;
            output.Add(new(best, amount));
            best.Remaining -= amount;
            best.Teams++;
            taken += amount;
        }
        return output;
    }

    private bool Strategist(OfficerState officer)
    {
        if (Ability(officer).Intelligence < 70) return false;
        foreach (int id in Skills(officer).Keys)
            if (rules.Tactics.TryGetValue(id, out var t) && t.Selectable && t.Effect is TacticEffect.Confusion or
                TacticEffect.Defection or TacticEffect.TrapSelection or TacticEffect.Illusion or TacticEffect.Sorcery or TacticEffect.Heal)
                return true;
        return false;
    }

    private IEnumerable<OfficerState> Companions(OfficerState[] ordered, int future, int slots)
    {
        if (slots <= 0) yield break;
        // Limit the pool even in capitals. Commanders are already reserved in the prefix.
        var pool = ordered.Skip(1 + future).Take(12).ToArray();
        var advisers = pool.Where(Strategist).OrderByDescending(p => Ability(p).Intelligence)
            .ThenBy(p => PersonnelRulebook.AffinityDistance(p, ordered[0])).ToArray();
        int used = 0;
        if (advisers.Length > 0 && !Strategist(ordered[0]))
        {
            yield return advisers[used++];
            if (--slots == 0) yield break;
        }
        foreach (var officer in pool)
        {
            if (advisers.Contains(officer)) continue;
            yield return officer;
            if (--slots == 0) yield break;
        }
        // The next team also needs access to a strategist, even if that leaves a slot empty here.
        for (int i = used + future; i < advisers.Length && slots-- > 0; i++)
            yield return advisers[i];
    }

    private OfficerState[] AttackPeople(OfficerState[] ordered, bool request, int future = 0, bool coordinated = false)
    {
        if (ordered.Length < 2) return [];
        var selected = new List<OfficerState> { ordered[0] };
        // Preserve a resident and the next commanders before rolling affinity for companions.
        int companions = Math.Min(4, Math.Min((ordered.Length - 1) / 2, ordered.Length - future - 2));
        var pool = coordinated ? Companions(ordered, future, companions) : ordered.Skip(1).Take(companions);
        foreach (var p in pool)
            if (random.Percent(request ? Ability(p).War + Ability(p).Leadership :
                Math.Max(0, 100 - PersonnelRulebook.AffinityDistance(p, ordered[0])))) selected.Add(p);
        return selected.ToArray();
    }

    private bool LaunchWave(SettlementState target, List<AttackSource> sources, long demand, long required,
        AttackSupport support, bool directed, long expectedRelief, AssaultPolicy policy)
    {
        bool reinforcing = support.Total > 0;
        int span = ReinforcementWindow + (reinforcing ? 0 : 9);
        var wave = new AssaultWave(support.Mix, span, expectedRelief);
        var allocations = Allocate(sources, demand, required);
        if (allocations.Count == 0 || allocations.Sum(a => (long)a.Soldiers) < required) return false;
        var batch = engine.PrepareDeployments(context);
        var plans = new List<(Sortie Sortie, long Credit, MarchRisk? Risk)>(allocations.Count);
        var reserved = new HashSet<int>();
        long spent = 0;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        foreach (var allocation in allocations)
        {
            var source = allocation.Source;
            var origin = source.Origin;
            int remaining = --source.Teams;
            var available = origin.Officers.Where(p => !reserved.Contains(p.Id)).ToArray();
            var members = AttackPeople(available, false, remaining, coordinated: true);
            if (members.Length == 0) continue;
            var plan = PlanSortie(origin.Place, members, allocation.Soldiers, order, target, null, false, false, 0,
                batch.AvailableMoney(origin.Place.Id) - spent, wave);
            if (plan is null) { Send(null); continue; }
            var command = plan.Command;
            var risk = AssessMarch(origin.Place, target.Id, plan.Route, command.FormationId, command.NavalFormationId,
                command.Soldiers, members.Max(m => Ability(m).Leadership));
            plans.Add((plan, MarchCredit(origin.Place, target, command.Soldiers, plan.Route.Days, directed), risk));
            wave = wave.Add(plan, IsSiege(plan.Command.FormationId) && !plan.Route.EndsOnWater);
            reserved.UnionWith(plan.Command.OfficerIds);
            spent += rules.Formations[plan.Command.FormationId].DeploymentCost;
            if (plan.Command.NavalFormationId is int naval) spent += rules.Formations[naval].DeploymentCost;
        }
        if (plans.Count == 0) return false;
        // Final formations may be slower than the screening formation. Choose the strongest arrival
        // window in this small wave, preferring the earliest finish on ties. Never split into lone attacks.
        int Wait(Sortie plan, int end) => reinforcing || plan.Occupation ? 0 : Math.Clamp(end - plan.Route.Days, 0, 9);
        long WindowCredit(int end)
        {
            long credit = 0;
            WaveExposure? exposure = null;
            foreach (var column in plans)
            {
                int days = column.Sortie.Route.Days;
                if (days < end - span || days > end) continue;
                credit += column.Credit;
                if (column.Risk is { } risk)
                    (exposure ??= new()).Add(risk, Wait(column.Sortie, end), column.Credit);
            }
            return exposure?.EffectiveCredit(credit, policy) ?? credit;
        }
        int arrival = plans.Max(p => p.Sortie.Route.Days);
        if (plans.Any(p => p.Sortie.Route.Days < arrival - span) ||
            plans.Any(p => p.Risk is not null) && plans.Any(p => p.Sortie.Route.Days != arrival))
            arrival = plans.Select(p => p.Sortie.Route.Days).Distinct().OrderByDescending(WindowCredit).ThenBy(end => end).First();
        var prepared = new List<(PreparedDeployment Ready, long Credit)>(plans.Count);
        long total = 0;
        WaveExposure? actual = null;
        foreach (var (plan, credit, risk) in plans)
        {
            if (plan.Route.Days < arrival - span || plan.Route.Days > arrival) continue;
            int wait = Wait(plan, arrival);
            var command = plan.Command with { DepartureDelayDays = wait };
            if (batch.TryPrepare(command, out var ready) != CommandRejection.None) { Send(null); continue; }
            if (risk is not null) (actual ??= new()).Add(risk, wait, credit);
            prepared.Add((ready!, credit));
            total += credit;
        }
        if (actual is not null) total = actual.EffectiveCredit(total, policy);
        if (prepared.Count == 0 || total < required || actual is not null && total <= 0) return false;
        if (!reinforcing && !Force.IsBarbarian && arrival >= 3 * ReinforcementWindow && !plans.Any(p => p.Sortie.Occupation) &&
            StageAssault(target, prepared, arrival, batch.AvailableMoney(prepared[0].Ready.Command.SettlementId)) is { } staging)
            prepared = staging;
        // Sequence is assigned only on submission. A rejected prefix invalidates Core's preparation reuse.
        foreach (var (ready, credit) in prepared)
        {
            if (!More || total < required || engine.GetSettlement(target.Id) is not { } current || !Target(current)) break;
            long sequence = World.Simulation.NextSequence;
            var command = ready.Command with { CommandId = SimulationIdentity.Command(sequence, Owner), Sequence = sequence };
            if (!Send(command, ready)) total -= credit;
        }
        return true;
    }
}
