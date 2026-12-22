using San9.Application.AI.Military.Deployment;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal readonly record struct AttackSupport(AssaultMix Mix, long Total, int? LastDay = null)
{
    internal long Own => Mix.Siege + Mix.Field;
}

internal sealed class AttackSource(AttackOrigin origin, int days, MarchRisk? risk, WorldPosition? waypoint = null, Route? survey = null)
{
    internal AttackOrigin Origin => origin;
    internal int Days => days;
    internal MarchRisk? Risk => risk;
    internal WorldPosition? Waypoint => waypoint;
    internal Route? Survey => survey;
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

internal readonly record struct PinningTarget(SettlementState Site, long Deadline, long Minimum);

internal sealed record AssaultColumn(Sortie Sortie, long Credit, MarchRisk? Risk, int Delay = 0)
{
    internal int Days => Sortie.Route.Days;
    internal DeployUnitCommand Command => Sortie.Command;
    internal int Lead { get; init; }
    internal int RallyDay => Days + Delay + Lead;
    internal bool Deferred => Delay > MaxDepartureDelay;
}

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

// Use the same observed forces and projected arrivals for any choice of risk tolerance.
internal readonly record struct TargetForecast(long KnownDefense, long PotentialRelief, AttackSupport Support,
    SiegeForecast Contest, long LossBeforeContact)
{
    internal AssaultNeed Requirements(AssaultPolicy policy)
    {
        long defense = KnownDefense + PotentialRelief;
        return new(defense, Support, policy.Advantage(defense - LossBeforeContact) - Support.Total,
            policy.MinimumWave(defense) - Support.Total, Contest);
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

internal sealed record Assault(SettlementState Target, List<AttackSource> Sources,
    AssaultPolicy Policy, bool Directed, AssaultNeed Need,
    List<Allocation> Columns, AssaultTiming Timing, WaveForecast Forecast)
{
    internal long ExpectedRelief => Need.Defense - Target.Soldiers;
}

// Both the survey and actual orders use the same clock. March credit is a
// readiness discount, never a casualty when estimating a future garrison.
internal sealed class WaveForecast
{
    private WaveExposure? exposure;
    private long credit;
    internal long Soldiers { get; private set; }
    internal int Contact { get; private set; } = int.MaxValue;
    internal MarchRisk? FirstRisk { get; private set; }
    internal long Loss => exposure?.Loss ?? 0;
    internal long Opposition { get; private set; }

    internal void Add(uint soldiers, int rallyDay, int wait, MarchRisk? risk, long strength)
    {
        if (rallyDay < Contact)
        {
            Contact = rallyDay;
            FirstRisk = risk;
        }
        Soldiers += soldiers;
        credit += strength;
        if (risk is null) return;
        Opposition = Math.Max(Opposition, risk.Opposition);
        (exposure ??= new()).Add(risk, wait, strength);
    }

    internal long Delivered(AssaultPolicy policy, Func<int, long, long> cover) =>
        exposure?.EffectiveCredit(credit, policy, cover) ?? credit;

    internal static WaveForecast Preview(List<Allocation> columns, AssaultTiming timing)
    {
        int end = columns.Max(c => c.Source.Days);
        var forecast = new WaveForecast();
        foreach (var (source, soldiers) in columns)
        {
            int wait = timing.Wait(source.Days, end);
            forecast.Add(soldiers, source.Days + wait, wait, source.Risk, soldiers);
        }
        return forecast;
    }
}
