using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private sealed record Battery(SettlementState Site, CombatStrength Strength, long FreeGarrison);
    private Dictionary<int, Battery>? batteries;

    private Battery EnemyBattery(int id)
    {
        batteries ??= [];
        if (batteries.TryGetValue(id, out var known)) return known;
        var site = engine.GetSettlement(id)!;
        long free = Fortified(site) ? site.Soldiers : 0;
        foreach (var unit in World.Units)
            if (unit.OwnerId != site.OwnerId && Active(unit) && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == id)
                free = Math.Max(0, free - unit.Soldiers);
        return batteries[id] = new(site, new(site.Soldiers, site.Morale, ResidentLeadership(site), 1, 10), free);
    }

    // Half-open day intervals keep slow terrain cheap. Simultaneous columns share one shot per site per day.
    internal readonly record struct FireInterval(int Site, long Start, long End, uint Damage);
    private sealed class Exposure(Battery battery)
    {
        internal Battery Battery => battery;
        internal long Days;
        // Require enough force to pass the strongest uncovered position, without adding
        // the same defenders to the destination's relief estimate a second time.
        internal long Guard => battery.FreeGarrison * Days / (Days + 1);
    }

    private sealed class MarchRisk
    {
        internal readonly Dictionary<int, Exposure> Sites = [];
        internal readonly List<FireInterval> Fire = [];
        internal long Loss;
        internal Exposure? Strongest;
        internal readonly Dictionary<int, long> Interceptors = [];
        internal long Opposition => Interceptors.Values.Sum() + (Strongest?.Guard ?? 0);

        // A risk-adjusted delivery estimate for ranking. Only ordinary fire counts as physical loss.
        internal long Delivery(uint troops) =>
            Math.Max(0, troops - Loss) * 100 / (100 + Opposition * 100 / Math.Max(1u, troops));
    }

    private MarchRisk? AssessMarch(SettlementState source, int target, Route route,
        int land, int? naval, uint soldiers, int leadership, bool entering = false)
    {
        if (route.Days <= (entering ? 1 : 0) || route.Cells.IsDefaultOrEmpty) return null;
        var threats = Navigation.Threats(Owner, land, naval, soldiers, target, route.Cells, route.Days, entering,
            Geography.FireMap(rules));
        if (threats.Count == 0) return null;
        var column = new CombatStrength(soldiers, source.Morale, leadership, 1, 10);
        var risk = new MarchRisk();
        foreach (var hit in threats)
        {
            if (!hit.IsSettlement)
            {
                risk.Interceptors[hit.Id] = Math.Max(risk.Interceptors.GetValueOrDefault(hit.Id), hit.Soldiers);
                continue;
            }
            var battery = EnemyBattery(hit.Id);
            if (!risk.Sites.TryGetValue(hit.Id, out var exposure)) risk.Sites[hit.Id] = exposure = new(battery);
            uint damage = CombatMath.TroopDamage(battery.Strength, column, hit.Attack, hit.Defense, false, 0, hit.Rockfall);
            exposure.Days += hit.End - hit.Start;
            if (risk.Strongest is null || exposure.Guard > risk.Strongest.Guard) risk.Strongest = exposure;
            risk.Loss += damage * (hit.End - hit.Start);
            if (damage > 0) risk.Fire.Add(new(hit.Id, hit.Start, hit.End, damage));
        }
        return risk;
    }

    private MarchRisk? ReturnRisk(SettlementState source, Sortie plan)
    {
        var cmd = plan.Command;
        return AssessMarch(source, cmd.Order.SettlementId!.Value, plan.Route, cmd.FormationId, cmd.NavalFormationId,
            cmd.Soldiers, cmd.OfficerIds.Max(id => Abilities[id].Leadership), entering: true);
    }

    private sealed class WaveExposure
    {
        private readonly List<FireInterval> fire = [];
        private readonly Dictionary<(bool Building, int Id), (long Guard, long Troops)> approaches = [];

        internal void Add(MarchRisk risk, int wait, long troops)
        {
            foreach (var (site, exposure) in risk.Sites)
            {
                var existing = approaches.GetValueOrDefault((true, site));
                approaches[(true, site)] = (Math.Max(existing.Guard, exposure.Guard), existing.Troops + troops);
            }
            foreach (var (id, pressure) in risk.Interceptors)
            {
                var existing = approaches.GetValueOrDefault((false, id));
                approaches[(false, id)] = (Math.Max(pressure, existing.Guard), existing.Troops + troops);
            }
            foreach (var hit in risk.Fire)
                fire.Add(hit with { Start = hit.Start + wait, End = hit.End + wait });
        }

        internal long EffectiveCredit(long total, AssaultPolicy policy)
        {
            // Troops on a different approach cannot escort this column past the garrison.
            foreach (var (guard, troops) in approaches.Values)
                if (troops < policy.MinimumWave(guard)) return 0;
            return Math.Max(0, total - SharedFireLoss(fire));
        }
    }

    internal static long SharedFireLoss(List<FireInterval> fire)
    {
        // Sweep each site's exposure in time order. Estimate the largest hit among simultaneous targets.
        fire.Sort((a, b) => a.Site != b.Site ? a.Site.CompareTo(b.Site) : a.Start.CompareTo(b.Start));
        long loss = 0;
        for (int i = 0; i < fire.Count;)
        {
            int site = fire[i].Site;
            long day = fire[i].Start;
            while (i < fire.Count && fire[i].Site == site)
            {
                day = Math.Max(day, fire[i].Start);
                long next = long.MaxValue;
                uint damage = 0;
                for (int j = i; j < fire.Count && fire[j].Site == site; j++)
                {
                    var hit = fire[j];
                    if (hit.Start > day) { next = Math.Min(next, hit.Start); break; }
                    if (hit.End <= day) continue;
                    next = Math.Min(next, hit.End);
                    damage = Math.Max(damage, hit.Damage);
                }
                loss += (next - day) * damage;
                day = next;
                while (i < fire.Count && fire[i].Site == site && fire[i].End <= day) i++;
            }
        }
        return loss;
    }
}
