using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal readonly record struct AttackSupport(AssaultMix Mix, long Total, int? LastDay = null)
{
    internal long Own => Mix.Siege + Mix.Field;
}

internal sealed class AttackSource(AttackOrigin origin, int days, MarchRisk? risk, WorldPosition? waypoint = null)
{
    internal AttackOrigin Origin => origin;
    internal int Days => days;
    internal MarchRisk? Risk => risk;
    internal WorldPosition? Waypoint => waypoint;
    internal long Value(long available)
    {
        if (risk is null) return TimelyStrength(available, days);
        long remaining = Math.Max(0, available - risk.Loss);
        long guard = risk.Opposition;
        long percent = available * 100 / (available + guard);
        return TimelyStrength(remaining, days) * percent / 100;
    }
}

internal readonly record struct Allocation(AttackSource Source, uint Soldiers);

internal sealed record AttackOrigin(SettlementState Place, OfficerState[] Officers, long Available,
    (int Land, int? Naval) Formations, long Potential)
{
    internal AttackOrigin? Spare { get; init; }

    // Assign the same guard to every operation against a given opponent. The
    // reserved commander may join only if this attack pins the threat directly.
    internal AttackOrigin? Against(Post post, int target)
    {
        var ready = post.CommanderId is not null && post.ThreatId != target ? Spare : this;
        if (ready is null) return null;
        long free = Place.Soldiers - post.Hold(target);
        if (free >= ready.Available) return ready;
        return free < MinimumAttack(Place) ? null : ready with { Available = free, Potential = Math.Min(ready.Potential, free) };
    }
}

// Advantage includes identified reserves that can sustain a campaign. Only real arrivals may
// satisfy Minimum. A rival can reduce the former, never supply the latter.
internal readonly record struct AssaultNeed(long Defense, AttackSupport Support, long Advantage, long Minimum,
    SiegeForecast Contest)
{
    internal long Total => Math.Max(Advantage, Minimum);
    internal bool Satisfied(long available, long delivered, int arrival, bool directed) =>
        available >= Advantage && delivered > 0 && delivered >= Minimum && !TooLate(arrival, directed);

    // A weak wall, an incoming relief force or a rival can make waiting costly.
    // Do not count the slower columns when judging an independent early attack.
    internal bool PreferEarly(SettlementState target, int arrival, long strength, AssaultNeed later, int end, bool directed) =>
        arrival < end && Support.Total == 0 && Satisfied(strength, strength, arrival, directed) &&
        (later.Defense > Defense || later.TooLate(end, directed) ||
            target.Durability > 0 && target.Durability <= target.MaxDurability / 5);

    internal bool TooLate(int arrival, bool directed) =>
        !directed && Support.Total == 0 && Contest.BeatenTo(Defense, arrival);
}

internal sealed record Assault(SettlementState Target, AttackOrigin Lead, List<AttackSource> Sources,
    AssaultPolicy Policy, bool Directed, AssaultNeed Need,
    List<Allocation> Columns, AssaultTiming Timing = default, ConstructionOrder? Build = null)
{
    internal long ExpectedRelief => Need.Defense - Target.Soldiers;

    // The same battery can fire at only one column per day. Count the shared
    // loss once for both the approach and the force left to hold the objective.
    internal (long Troops, int Contact, long Loss, long Opposition) ApproachCost()
    {
        int end = Columns.Max(c => c.Source.Days);
        int first = end;
        long troops = 0, opposition = 0;
        List<FireInterval>? fire = null;
        foreach (var (source, soldiers) in Columns)
        {
            int delay = Timing.Wait(source.Days, end);
            first = Math.Min(first, source.Days + delay);
            troops += soldiers;
            if (source.Risk is not { } risk) continue;
            opposition = Math.Max(opposition, risk.Opposition);
            foreach (var hit in risk.Fire)
                (fire ??= []).Add(hit with { Start = hit.Start + delay, End = hit.End + delay });
        }
        return (troops, first, fire is null ? 0 : WaveExposure.SharedFireLoss(fire), opposition);
    }
}
