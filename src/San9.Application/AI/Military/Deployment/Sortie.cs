using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Deployment;

internal sealed record Sortie(DeployUnitCommand Command, Route Route, bool Occupation);

internal readonly record struct SiegePreview((int Land, int? Naval) Pair, OfficerState[] Members, AssaultPower Power);

// This preview has exactly the equipment and footprint of the eventual return order.
// Assign tactics and command identity only when the column is selected.
internal sealed record ReturnMarch(SettlementState Source, int Destination, OfficerState[] Members,
    uint Soldiers, int Land, int? Naval, Route Route);

internal readonly record struct AssaultMix(long Siege, long Field, long SiegeRisk = 0, long FieldRisk = 0)
{
    private const int RiskDays = 2 * ReinforcementWindow;
    private const int MinimumSiegePercent = 45;

    internal AssaultMix Add(bool siege, uint soldiers, long risk = 0) => siege
        ? this with { Siege = Siege + soldiers, SiegeRisk = SiegeRisk + risk }
        : this with { Field = Field + soldiers, FieldRisk = FieldRisk + risk };

    internal bool CanEscort(uint soldiers, int days)
    {
        // Leave a small margin below half because entire teams must take the same role.
        int exposure = Math.Min(days, RiskDays);
        long siege = Siege - SiegeRisk * exposure / RiskDays;
        long field = Field - FieldRisk * exposure / RiskDays;
        return siege * 100 >= (siege + field + soldiers) * MinimumSiegePercent;
    }
}

// The command limit applies to a single order. A coordinated opening may
// leave a faster partner at home until a later order window.
internal readonly record struct AssaultTiming(int MaxWait, int? Deadline = null)
{
    internal static AssaultTiming Coordinated => new(int.MaxValue);
    internal static AssaultTiming For(SettlementState target, int? supportUntil, bool barbarian) =>
        supportUntil.HasValue ? new(0, supportUntil) : target.Soldiers == 0 ? default :
        barbarian ? new(MaxDepartureDelay) : Coordinated;

    internal int Wait(int days, int end) => Math.Min(MaxWait, Math.Max(0, end - days));
    internal int Miss(int days, int end) => Deadline is int last ? Math.Max(0, end - last) :
        days >= end ? 0 : Math.Max(0, end - days - Wait(days, end) - ReinforcementWindow);
}

internal readonly record struct AssaultWave(AssaultMix Mix, AssaultTiming Timing, long ExpectedRelief,
    int? First = null, int Last = 0, bool Detachment = false)
{
    internal AssaultWave Add(Sortie plan, bool siege) => this with
    {
        Mix = Mix.Add(siege, plan.Command.Soldiers),
        First = Math.Min(First ?? plan.Route.Days, plan.Route.Days), Last = Math.Max(Last, plan.Route.Days)
    };

    // An army already in the field cannot wait at home for a slower formation.
    private int LateBy(int days) => Timing.Miss(First ?? days, days);

    internal int Miss(int days) => Timing.Deadline.HasValue ? LateBy(days) : Math.Max(LateBy(days), Timing.Miss(days, Last));

    internal bool StillLate(int days, FormationRule current, FormationRule alternative)
    {
        int late = LateBy(days);
        return late > 0 && (long)days * current.MovementBudget > (long)(days - late) * alternative.MovementBudget;
    }
}

// Commandable is the physical limit after leaving a resident. Depth only credits
// funded follow-up teams, discounted by their wait. First can fight this turn.
internal readonly record struct StrengthEstimate(long First, long Depth, int Teams, long Cost, long Commandable);
