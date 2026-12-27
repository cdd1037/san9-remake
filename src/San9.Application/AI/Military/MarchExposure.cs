using San9.Core.Domain;

namespace San9.Application.AI.Military;

internal sealed record Battery(SettlementState Site, CombatStrength Strength, long FreeGarrison)
{
    internal long? CounterattackCapacity { get; set; }
}

// Half-open day intervals keep slow terrain cheap. Simultaneous columns share one shot per site per day.
internal readonly record struct FireInterval(int Site, long Start, long End, uint Damage);
internal sealed class Exposure(Battery battery)
{
    internal Battery Battery => battery;
    internal long Days;
    internal long Loss;
    internal long First = long.MaxValue;
    internal long Sortie;
    // Require enough force to pass the strongest uncovered position, without adding
    // the same defenders to the destination's relief estimate a second time.
    internal long Guard => Math.Max(Sortie, battery.FreeGarrison * Days / (Days + 1));
}

internal sealed class MarchRisk
{
    internal readonly Dictionary<int, Exposure> Sites = [];
    internal readonly List<FireInterval> Fire = [];
    internal long Loss;
    internal Exposure? Strongest;
    internal readonly Dictionary<int, (long Troops, long Start, long End)> Interceptors = [];
    internal long Opposition
    {
        get
        {
            long troops = (Strongest?.Guard ?? 0) + Flank;
            foreach (var enemy in Interceptors.Values) troops += enemy.Troops;
            return troops;
        }
    }
    internal long Flank;
    internal (bool Building, int Id) FlankedAt;

    // A risk-adjusted delivery estimate for ranking. Only ordinary fire counts as physical loss.
    internal long Delivery(uint troops) =>
        Math.Max(0, troops - Loss) * 100 / (100 + Opposition * 100 / Math.Max(1u, troops));
}

/// <summary>Compare columns on the same clock. A supporting order that pins
/// a site differs from an escort marching through its reach.</summary>
internal sealed class WaveExposure
{
    private readonly record struct Passage(bool Building, int Id, long Start, long End, long Troops, long Opposition, long Loss = 0)
    {
        internal bool PresentAt(Passage site, long day) =>
            Id == site.Id && Building == site.Building && Start <= day && day < End;
    }

    private readonly List<FireInterval> fire = [];
    private readonly List<Passage> passages = [];
    private long? loss;
    internal long Loss => loss ??= SharedFireLoss(fire);

    internal void Add(MarchRisk risk, int wait, long troops, bool escort = false)
    {
        // An escort contributes its survivors. Fire from the shared position is already
        // charged to the main column when checking that crossing.
        long Present(long sharedLoss = 0) => escort ? Math.Max(0, troops - (risk.Loss - sharedLoss)) : troops;
        foreach (var (site, hit) in risk.Sites)
        {
            long guard = hit.Guard + (risk.FlankedAt == (true, site) ? risk.Flank : 0);
            long start = hit.First + wait;
            passages.Add(new(true, site, start, start + Math.Max(1, hit.Days), Present(hit.Loss), escort ? 0 : guard, hit.Loss));
        }
        foreach (var (id, enemy) in risk.Interceptors)
        {
            long guard = enemy.Troops + (risk.FlankedAt == (false, id) ? risk.Flank : 0);
            passages.Add(new(false, id, enemy.Start + wait, enemy.End + wait, Present(), escort ? 0 : guard));
        }
        if (escort || risk.Fire.Count == 0) return;
        loss = null;
        foreach (var hit in risk.Fire)
            fire.Add(hit with { Start = hit.Start + wait, End = hit.End + wait });
    }

    internal long EffectiveCredit(long total, AssaultPolicy policy, Func<int, long, long>? cover = null)
    {
        foreach (var hit in passages)
        {
            if (hit.Opposition == 0) continue;
            // Test each crossing after its own exposure. Overlapping columns share the fire,
            // so don't subtract every escort's individual forecast from the group.
            long needed = policy.MinimumWave(hit.Opposition) + hit.Loss;
            if (hit.Troops >= needed) continue;
            long together = PeakStrength(hit, needed);
            if (together >= needed) continue;
            long held = hit.Building ? cover?.Invoke(hit.Id, hit.Start) ?? 0 : 0;
            if (Math.Max(0, together - hit.Loss) < policy.MinimumWave(Math.Max(0, hit.Opposition - held))) return 0;
        }
        return Math.Max(0, total - Loss);
    }

    // Only arrivals can increase strength. Two escorts may each meet the main
    // column without ever being present together at the threatened position.
    private long PeakStrength(Passage hit, long needed)
    {
        long peak = 0;
        foreach (var arrival in passages)
        {
            if (!hit.PresentAt(arrival, arrival.Start)) continue;
            long present = 0;
            foreach (var other in passages)
                if (other.PresentAt(hit, arrival.Start)) present += other.Troops;
            peak = Math.Max(peak, present);
            if (peak >= needed) break;
        }
        return peak;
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
