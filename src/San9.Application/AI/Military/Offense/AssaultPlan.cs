using System.Collections.Immutable;
using San9.Application.AI.Military.Deployment;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal readonly record struct AttackSupport(AssaultMix Mix, long Total)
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

internal sealed record AttackOrigin(SettlementState Place, OfficerState[] Officers, long Reserve,
    (int Land, int? Naval) Formations, long Potential)
{
    internal AttackOrigin? Spare { get; init; }
}

internal sealed record Assault(SettlementState Target, AttackOrigin Lead, ImmutableArray<int> Regions,
    List<AttackSource> Sources, AttackSupport Support, long Defense, AssaultPolicy Policy, bool Directed)
{
    internal long Required => Policy.MinimumWave(Defense) - Support.Total;
}
